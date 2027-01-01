using System.Buffers.Binary;
using System.Text.Json;
using Shiyin.Data;
using Shiyin.IO;
using Shiyin.LLM;
using Shiyin.Model;
using Shiyin.Services;
using Shiyin.Services.Capture;
using Shiyin.Text;
using Shiyin.Transcribe;
using Shiyin.Whisper;
using Xunit;

namespace Shiyin.Tests;

/// <summary>會議多選、清空垃圾桶（R88）、刪除一句（R89）、從某一句分成兩場（R90）：M§62～§64、design-windows §11.23</summary>
public sealed partial class MeetingEditTests : IDisposable
{
    readonly TempHome home = new();
    readonly ShiyinPaths paths;
    readonly AppDatabase db;
    readonly HttpClient http = new();
    readonly List<string> notices = [], errors = [];

    public MeetingEditTests()
    {
        paths = new ShiyinPaths(home.Path);
        paths.EnsureDirectories();
        db = new AppDatabase(paths.Database, paths.Backups);
    }

    public void Dispose()
    {
        http.Dispose();
        db.Dispose();
        home.Dispose();
    }

    sealed class NoTools : IToolLocator
    {
        public ToolCommand? Find(string name) => null;
    }

    sealed class Keys : IKeyStore
    {
        public string? Read(string account) => "sk-test";
        public bool Exists(string account) => true;
    }

    sealed class NoEngines : ISpeechEngines
    {
        public List<TranscribedSegment> Qwen(float[] samples, IReadOnlyList<(int Start, int End)> chunks, MeetingLanguage language,
                                             IReadOnlyList<string> glossary, bool retry, bool guard, WhisperControl control) => throw new NotSupportedException();
        public (List<TranscribedSegment> Segments, List<int> Seams, int SampleCount) WhisperFile(IAudioStream audio, double chunkSeconds,
            string model, string prompt, string language, WhisperControl control) => throw new NotSupportedException();
        public List<TranscribedSegment> WhisperSamples(float[] samples, IReadOnlyList<(int Start, int End)> chunks, string model, string prompt,
            string language, WhisperControl control) => throw new NotSupportedException();
        public List<TranscribedSegment> Fast(IAudioStream audio, MeetingLanguage language, Action<double> progress, CancellationToken cancel) =>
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

    /// <summary>provider：llmProvider 的設定（none 是整理工具沒設定好）。工作佇列不啟動，排了的工作留在資料庫</summary>
    AppController Controller(string provider = "none")
    {
        var settings = AppSettings.InMemory(new Dictionary<string, string> { ["llmProvider"] = provider, ["liveTranscription"] = "NO" });
        var catalog = Enum.GetValues<ModelStore.Model>().ToDictionary(m => m, m => new ModelStore.ModelInfo(m.ToString(), [new($"{m}.bin", NowhereUrl, 1, "")]));
        var models = new ModelStore(paths.Models, http, catalog);
        var runner = new JobRunner(db, settings, paths, models, new LLMClient(new Keys(), new NoTools(), new ProcessRunner(), http), new WavDecoder(),
            new NoEngines(), new NoCompressor(), NoPower.Instance);
        var recorder = new Recorder(settings, paths, NoPower.Instance, new Recorder.Hooks((_, _) => [], _ => null, null, _ => null));
        var controller = new AppController(db, settings, paths, models, runner, recorder, new WavDecoder(), null, "4.8.1");
        controller.Notice += notices.Add;
        controller.Error += errors.Add;
        return controller;
    }

    static float[] OneHot(int i)
    {
        var v = new float[40];
        v[i] = 1;
        return v;
    }

    /// <summary>雙聲道、16 位元的 WAV：左右聲道不一樣，每個取樣都不同（切開後逐個比對）</summary>
    static void WriteStereo(string path, double seconds)
    {
        var count = (int)(seconds * 16000);
        using var writer = new WavWriter(path, 2);
        writer.Write([Enumerable.Range(0, count).Select(i => 0.3f * MathF.Sin(i * 0.013f)).ToArray(),
                      Enumerable.Range(0, count).Select(i => 0.2f * MathF.Cos(i * 0.0071f) + (i % 7) / 10000f).ToArray()], count);
    }

    static byte[] WavData(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var at = 12;
        while (at + 8 <= bytes.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(bytes, at, 4);
            var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4));
            if (id == "data") return bytes[(at + 8)..(at + 8 + size)];
            at += 8 + size + size % 2;
        }
        throw new InvalidDataException("no data");
    }

    /// <summary>
    /// 分割會議用的測試會議（同 Mac 驗證的樣子）：8 句、3 位說話者，切在 90.8 秒那句：說話者 1 兩邊都有（Carl）、2 只在後段（Dana）、3 只在前段；
    /// 前後段各一則校正建議；標記重點 30、120.5 秒；錄音是 180 秒的雙聲道 WAV
    /// </summary>
    long SeedSplitMeeting(bool audio = true)
    {
        var meeting = db.InsertMeeting(new Meeting
        {
            Title = "ami-stereo", SourceFilename = "ami-stereo.wav", MeetingDate = "2026-11-16", CreatedAt = "2026-11-16T01:00:00Z", DurationSeconds = 180,
            Channels = "both", FolderId = db.CreateFolder("專案"), Language = "en", TemplateId = "general", Source = "recording", TranscribedWith = "breeze", MinSpeakers = 3,
            Participants = "Carl, Dana", UserNotes = "我的筆記", Notes = null,
        }, audio ? "wav" : null);
        var id = meeting.Id!.Value;
        if (audio) WriteStereo(paths.AudioPath(meeting), 180);
        (double, double, int, string)[] lines =
        [
            (0, 10, 1, "one"), (10, 30, 3, "two"), (30, 60, 1, "three"), (60, 90.8, 3, "four"),
            (90.8, 100, 2, "five"), (100, 120, 1, "six"), (120, 150, 2, "seven"), (150, 180, 1, "eight"),
        ];
        db.SaveTranscript(id, lines.Select((l, i) => new Segment { MeetingId = id, Seq = i, Start = l.Item1, End = l.Item2, Speaker = l.Item3, Text = l.Item4 }).ToList(),
            180, 3, new Dictionary<int, SpeakerVoice> { [1] = new(OneHot(1), 60, "mix"), [2] = new(OneHot(2), 40, "mix"), [3] = new(OneHot(3), 50, "mix") });
        db.RenameSpeaker(id, 1, "Carl");
        db.LearnVoiceprint(id, 1, "Carl");
        db.RenameSpeaker(id, 2, "Dana");
        db.LearnVoiceprint(id, 2, "Dana");
        var segments = db.Segments(id);
        db.SaveCorrections(id, [
            new Correction { MeetingId = id, SegmentId = segments[2].Id!.Value, Original = "three", Suggestion = "tree", Reason = "a" },
            new Correction { MeetingId = id, SegmentId = segments[6].Id!.Value, Original = "seven", Suggestion = "heaven", Reason = "b" },
        ]);
        db.AddBookmark(id, 30);
        db.AddBookmark(id, 120.5, "重點");
        // 說話者的調整可以復原（分割後要清掉）
        db.ReassignSegments(id, [segments[0].Id!.Value], 1, "x");
        return id;
    }

    // MARK: 分割會議（R90、M§64）

    [Fact]
    public async Task SplitMeetingMovesTranscriptAudioSpeakers()
    {
        var controller = Controller();
        var id = SeedSplitMeeting();
        db.SetMicPauses(id, [new MicPause(40, 50)]);
        var original = db.Meeting(id)!;
        var before = WavData(paths.AudioPath(original));
        var cutSegment = db.Segments(id)[4];
        Assert.Equal(90.8, cutSegment.Start);
        var released = new List<long>();
        var replaced = new List<long>();
        controller.ReleasingAudio += released.Add;
        controller.AudioReplaced += replaced.Add;

        await controller.SplitMeeting(id, cutSegment.Id!.Value);
        Assert.Empty(errors);
        Assert.Null(controller.ApplyingEdit);
        // 麥克風暫停的標示（M§90.2）：分成兩場後時間對不上，拿掉
        Assert.Empty(db.MicPauses(id));
        var created = db.MeetingRows().Select(r => r.Meeting).Single(m => m.Id != id);
        var newId = created.Id!.Value;

        // 新的一場：標題加「（2）」、其他欄位照原本的、開始時間加切點、長度相減；筆記、紀錄沒有
        Assert.Equal("ami-stereo（2）", created.Title);
        Assert.Equal(("2026-11-16", "both", "專案", "en", "recording", "breeze", (int?)3, "Carl, Dana"),
            (created.MeetingDate, created.Channels, db.FolderName(created.FolderId), created.Language, created.Source, created.TranscribedWith, created.MinSpeakers, created.Participants));
        Assert.Equal("2026-11-16T01:01:30Z", created.CreatedAt);
        Assert.Equal(89, created.DurationSeconds);
        Assert.Equal("", created.UserNotes);
        Assert.Null(created.Notes);
        Assert.Equal($"{newId}.wav", created.AudioFile);
        var kept = db.Meeting(id)!;
        Assert.Equal(91, kept.DurationSeconds);
        Assert.Equal("我的筆記", kept.UserNotes);
        Assert.Equal($"{id}.wav", kept.AudioFile);

        // 逐字稿：前 4 句留著、後 4 句搬過去，時間從 0 開始、seq 重新編
        Assert.Equal(["one", "two", "three", "four"], db.Segments(id).Select(s => s.Text));
        Assert.Equal([0, 1, 2, 3], db.Segments(id).Select(s => s.Seq));
        var moved = db.Segments(newId);
        Assert.Equal(["five", "six", "seven", "eight"], moved.Select(s => s.Text));
        Assert.Equal([0, 1, 2, 3], moved.Select(s => s.Seq));
        Assert.Equal([0, 9.2, 29.2, 59.2], moved.Select(s => Math.Round(s.Start, 6)));
        Assert.Equal(89.2, Math.Round(moved[^1].End, 6));
        // 校正建議跟著段落；搜尋索引的會議跟著換
        Assert.Equal(["three"], db.Corrections(id).Select(c => c.Original));
        Assert.Equal(["seven"], db.Corrections(newId).Select(c => c.Original));
        Assert.Equal(moved[2].Id, db.Corrections(newId)[0].SegmentId);
        Assert.Contains(db.Search("seven"), h => h.MeetingId == newId && h.Kind == SearchKind.Segment);
        Assert.Contains(db.Search("three"), h => h.MeetingId == id && h.Kind == SearchKind.Segment);
        Assert.Contains(db.Search("ami-stereo（2）"), h => h.MeetingId == newId && h.Kind == SearchKind.Title);
        var searchRows = db.Read(d => d.Query("SELECT meeting_id, COUNT(*) AS n FROM search WHERE kind = 'segment' GROUP BY meeting_id ORDER BY meeting_id"))
            .Select(r => (r.Long("meeting_id"), r.Int("n"))).ToList();
        Assert.Equal([(id, 4), (newId, 4)], searchRows);
        // 標記重點：120.5 秒的搬過去變 29.7 秒，30 秒的留著
        Assert.Equal([30.0], db.Bookmarks(id).Select(b => b.Time));
        Assert.Equal([29.7], db.Bookmarks(newId).Select(b => Math.Round(b.Time, 6)));
        Assert.Equal("重點", db.Bookmarks(newId)[0].Label);

        // 說話者：Carl 兩邊都有、聲紋留在原本那場；Dana 只在後段，聲紋改指新的一場；說話者 3 只在前段
        Assert.Equal([1, 3], db.Speakers(id).Select(s => s.Idx));
        Assert.Equal([1, 2], db.Speakers(newId).Select(s => s.Idx));
        Assert.Equal(["Carl", "Dana"], db.Speakers(newId).Select(s => s.Name));
        var voiceprints = db.Read(d => d.Query("SELECT p.name, v.meeting_id FROM voiceprints v JOIN people p ON p.id = v.person_id ORDER BY p.name"))
            .Select(r => (r.Str("name"), r.Long("meeting_id"))).ToList();
        Assert.Equal([("Carl", id), ("Dana", newId)], voiceprints);
        // 段落換了，原本那場的說話者復原清掉
        Assert.Null(db.SpeakerUndoLabel(id));

        // 錄音：前段、後段跟原本的錄音逐個位元組相同（2 聲道 16 位元，切在 90.8 × 16000 = 1,452,800 個音框）
        var head = WavData(paths.AudioPath(kept));
        var tail = WavData(paths.AudioPath(created));
        Assert.Equal(1_452_800 * 4, head.Length);
        Assert.Equal(before.Length, head.Length + tail.Length);
        Assert.True(before.AsSpan(0, head.Length).SequenceEqual(head));
        Assert.True(before.AsSpan(head.Length).SequenceEqual(tail));
        using (var reader = new WavReader(paths.AudioPath(created))) Assert.Equal((2, 16000, 16), (reader.Channels, reader.SampleRate, reader.BitsPerSample));
        Assert.Equal([id], released);
        Assert.Equal([id], replaced);
        Assert.Empty(Directory.GetFileSystemEntries(paths.Tmp));

        // 整理工具沒設定好：不排工作，說明怎麼重新整理
        Assert.Null(db.LatestJob(newId));
        Assert.Equal("已分成兩場：「ami-stereo（2）」。會議紀錄要重新整理，設定好整理工具後按「重新整理」", notices[^1]);
        // 分成兩場也能還原（R107.8、D180）：原本的錄音搬到 audio\edits\、快照記著分出去的那場
        Assert.True(File.Exists(Path.Combine(paths.EditsAudio, $"{id}.wav")));
        Assert.Equal([newId], db.EditRecord(id)!.SplitIds);
    }

    /// <summary>整理工具設定好時兩場都排重新整理（R90.3）；錄音檔不見的會議只分逐字稿（R90.4）</summary>
    [Fact]
    public async Task SplitMeetingWithoutAudioQueuesSummaries()
    {
        var controller = Controller("anthropic");
        var id = SeedSplitMeeting(audio: false);
        await controller.SplitMeeting(id, db.Segments(id)[4].Id!.Value);
        var newId = db.MeetingRows().Single(r => r.Id != id).Id;
        Assert.Equal("", db.Meeting(newId)!.AudioFile);
        Assert.Equal(JobKind.Summarize, db.LatestJob(id)!.Kind);
        Assert.Equal(JobKind.Summarize, db.LatestJob(newId)!.Kind);
        Assert.Equal("已分成兩場：「ami-stereo（2）」。會議紀錄正在重新整理", notices[^1]);
    }

    /// <summary>擋下來（R90.4）：垃圾桶裡、有工作在排、第一句；會議數不變</summary>
    [Fact]
    public async Task SplitMeetingIsBlocked()
    {
        var controller = Controller();
        var id = SeedSplitMeeting();
        var segments = db.Segments(id);
        await controller.SplitMeeting(id, segments[0].Id!.Value);   // 第一句：切點是 0，不分
        db.Enqueue(id, JobKind.Correct);
        await controller.SplitMeeting(id, segments[4].Id!.Value);
        Assert.Equal("正在處理這場會議，完成後才能編輯", notices[^1]);
        db.Write(d => d.Execute("DELETE FROM jobs"));
        db.SetTrashed(id, true);
        await controller.SplitMeeting(id, segments[4].Id!.Value);
        Assert.Equal("垃圾桶裡的會議要先還原才能操作", notices[^1]);
        Assert.Single(db.MeetingRows(trash: true));
        Assert.Empty(db.MeetingRows());
        Assert.Equal(8, db.Segments(id).Count);
    }

    /// <summary>一場的 WAV 照位元組接（M§81.2）：浮點、有 LIST 區段的檔案格式不變；片段超出錄音的部分當成沒有</summary>
    [Fact]
    public async Task ComposeWavKeepsFormat()
    {
        // 32 位元浮點、單聲道、8 kHz，fmt 18 位元組（cbSize），data 前面有 LIST 區段
        var frames = 8000 * 3;
        var data = new byte[frames * 4];
        for (var i = 0; i < frames; i++) BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(i * 4), MathF.Sin(i * 0.01f));
        var fmt = new byte[18];
        BinaryPrimitives.WriteUInt16LittleEndian(fmt, 3);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.AsSpan(4), 8000);
        BinaryPrimitives.WriteUInt32LittleEndian(fmt.AsSpan(8), 32000);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(12), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(fmt.AsSpan(14), 32);
        using var file = new MemoryStream();
        void Chunk(string id, byte[] body)
        {
            file.Write(System.Text.Encoding.ASCII.GetBytes(id));
            file.Write(BitConverter.GetBytes((uint)body.Length));
            file.Write(body);
            if (body.Length % 2 == 1) file.WriteByte(0);
        }
        file.Write("RIFF"u8);
        file.Write(BitConverter.GetBytes(0u));
        file.Write("WAVE"u8);
        Chunk("fmt ", fmt);
        Chunk("LIST", "INFOabc"u8.ToArray());
        Chunk("data", data);
        var source = Path.Combine(home.Path, "float.wav");
        File.WriteAllBytes(source, file.ToArray());

        // 0.5～1.25 秒、2～5 秒（錄音只到 3 秒）
        var dir = paths.MakeTempDirectory();
        var output = AudioEdit.ComposeWav(new EditPlan([new(1, 0.5, 1.25), new(1, 2, 5)]), source, dir);
        using (var reader = new WavReader(output)) Assert.Equal((1, 8000, 32, true, 6_000L + 8_000L), (reader.Channels, reader.SampleRate, reader.BitsPerSample, reader.IsFloat, reader.Frames));
        Assert.True(data.AsSpan(4_000 * 4, 6_000 * 4).ToArray().Concat(data.AsSpan(16_000 * 4).ToArray()).SequenceEqual(WavData(output)));
        // fmt 區段原樣（18 位元組）
        Assert.True(File.ReadAllBytes(output).AsSpan(20, 18).SequenceEqual(fmt));
        // 只接 WAV 的版本：其他格式說不支援
        await Assert.ThrowsAsync<IOException>(() => new AudioEdit.WavOnly().Compose(new EditPlan([new(1, 0, 1), new(2, 0, 1)]),
            new Dictionary<long, string> { [1] = source, [2] = Path.Combine(home.Path, "a.mp3") }, dir, default));
    }

    // MARK: 編輯會議（R107、M§81、design-windows §11.40）

    /// <summary>單聲道 16 位元的 WAV，每個取樣都不同（接好後逐個比對）</summary>
    static void WriteMono(string path, double seconds, int rate = 16000, float offset = 0)
    {
        var count = (int)Math.Round(seconds * rate);
        using var writer = new WavWriter(path, 1, rate);
        writer.Write([Enumerable.Range(0, count).Select(i => offset + 0.4f * MathF.Sin(i * 0.0037f) + (i % 11) / 20000f).ToArray()], count);
    }

    /// <summary>資料表的內容（不含 id、更新時間：還原時句子用新的 id 放回，同 Mac）</summary>
    string Snapshot(long id)
    {
        var m = db.Meeting(id)!;
        var lines = new List<string> { $"{m.Title}|{m.DurationSeconds}|{m.AudioFile}|{m.UserNotes}|{m.Notes}|{m.NotesBy}|{m.NotesDraft}|{m.CreatedAt}|{m.MeetingDate}|{m.Participants}|{m.DeletedAt is null}" };
        foreach (var kind in new[] { "final", "live" })
            lines.AddRange(db.Segments(id, kind).Select(s => $"{s.Kind}|{s.Seq}|{s.Start}|{s.End}|{s.Text}|{s.Speaker}|{s.LowConfidence}|{s.Channel}|{s.SpeakerManual}"));
        lines.AddRange(db.Bookmarks(id).Select(b => $"b|{b.Time}|{b.Label}"));
        lines.AddRange(db.Speakers(id).Select(s => $"s|{s.Idx}|{s.Name}|{s.NameSource}|{s.PersonId}|{Convert.ToBase64String(s.Embedding ?? [])}|{s.SpeechSeconds}|{s.AudioSource}"));
        lines.AddRange(db.Corrections(id).Select(c => $"c|{db.Segments([c.SegmentId]).Single().Text}|{c.Original}|{c.Suggestion}|{c.Status}"));
        lines.AddRange(db.Documents(id).Select(d => $"d|{d.Name}|{d.File}"));
        return string.Join("\n", lines);
    }

    /// <summary>59 秒的會議（同 Mac 驗證的樣子）：五句、兩位說話者、標記重點 10／30／50、我的筆記有時間點、會議紀錄有時間點</summary>
    long SeedTrimMeeting()
    {
        var meeting = db.InsertMeeting(new Meeting
        {
            Title = "包裝會議", SourceFilename = "a.wav", MeetingDate = "2026-11-16", CreatedAt = "2026-11-16T02:00:00Z", DurationSeconds = 59,
            Language = "zh", UserNotes = "[00:08] 包裝\n[00:20] 預算\n沒有時間的一行\n[00:50] 結論",
        }, "wav");
        var id = meeting.Id!.Value;
        WriteMono(paths.AudioPath(meeting), 59);
        (double, double, int, string)[] lines = [(0, 6.26, 1, "開場"), (14.98, 20.78, 2, "包裝"), (20.78, 24.96, 1, "閒聊"), (29.6, 34, 2, "預算"), (54, 58, 1, "散會")];
        db.SaveTranscript(id, lines.Select((l, i) => new Segment { MeetingId = id, Seq = i, Start = l.Item1, End = l.Item2, Speaker = l.Item3, Text = l.Item4 }).ToList(),
            59, 2, new Dictionary<int, SpeakerVoice> { [1] = new(OneHot(1), 20, "mix"), [2] = new(OneHot(2), 10, "mix") });
        db.RenameSpeaker(id, 2, "小美");
        foreach (var t in new[] { 10.0, 30, 50 }) db.AddBookmark(id, t);
        db.SaveNotes(id, new MeetingNotes { Title = "包裝會議", Summary = [new("包裝定案", "00:15")], Topics = [new("預算", "00:25", [new("先抓五萬", "00:31")])] },
            "claude", "整理", NotesSource.Generated);
        db.SaveCorrections(id, [new Correction { MeetingId = id, SegmentId = db.Segments(id)[3].Id!.Value, Original = "預算", Suggestion = "預算表", Reason = "r" }]);
        return id;
    }

    /// <summary>裁掉開頭、結尾，刪掉中間一段（R107.3、R107.4）：時間、錄音、標記、筆記、會議紀錄都跟著移；還原後一字不差（R107.8）</summary>
    [Fact]
    public async Task TrimDeleteAndRestore()
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var before = Snapshot(id);
        var audioBefore = File.ReadAllBytes(paths.AudioPath(db.Meeting(id)!));
        var released = new List<long>();
        controller.ReleasingAudio += released.Add;

        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 20), new(id, 30, 55)]), null);
        Assert.Empty(errors);
        Assert.Null(controller.ApplyingEdit);
        Assert.Equal("已編輯「包裝會議」。會議紀錄要重新整理，設定好整理工具後按「重新整理」", notices[^1]);
        var m = db.Meeting(id)!;
        Assert.Equal((43, $"{id}.wav", "2026-11-16T02:00:02Z"), (m.DurationSeconds, m.AudioFile, m.CreatedAt));
        // 句子看中點：閒聊（中點 22.87）、散會（56）刪掉，其他夾在片段裡再對應
        var segments = db.Segments(id);
        Assert.Equal(["開場", "包裝", "預算"], segments.Select(s => s.Text));
        Assert.Equal([(0.0, 4.26), (12.98, 18.0), (18.0, 22.0)], segments.Select(s => (Math.Round(s.Start, 6), Math.Round(s.End, 6))));
        Assert.Equal([0, 1, 2], segments.Select(s => s.Seq));
        Assert.Equal([8.0, 18, 38], db.Bookmarks(id).Select(b => Math.Round(b.Time, 6)));
        Assert.Equal("[00:06] 包裝\n[00:18] 預算\n沒有時間的一行\n[00:38] 結論", m.UserNotes);
        // 會議紀錄的時間點移到切口，舊的存成「編輯會議前」
        Assert.Equal(("00:13", "00:18", "00:19"), (m.DecodedNotes!.Summary[0].Time, m.DecodedNotes.Topics[0].Start, m.DecodedNotes.Topics[0].Points[0].Time));
        Assert.Equal("編輯會議前", db.Read(d => d.Scalar("SELECT reason FROM notes_versions WHERE meeting_id = ? ORDER BY id DESC LIMIT 1", id)));
        Assert.Single(db.Corrections(id));
        Assert.DoesNotContain(db.Search("閒聊"), h => h.Kind == SearchKind.Segment);
        // 錄音：2～20、30～55 秒的取樣接起來（16 位元單聲道，格式不變）；原本的搬到 audio\edits\
        var source = WavData(Path.Combine(paths.EditsAudio, $"{id}.wav"));
        var edited = WavData(paths.AudioPath(m));
        Assert.True(source.AsSpan(32_000 * 2, 288_000 * 2).ToArray().Concat(source.AsSpan(480_000 * 2, 400_000 * 2).ToArray()).SequenceEqual(edited));
        Assert.Equal(audioBefore, File.ReadAllBytes(Path.Combine(paths.EditsAudio, $"{id}.wav")));
        Assert.Equal([id], released);
        var record = db.EditRecord(id)!;
        Assert.Equal(("edits/" + id + ".wav", 30), (record.AudioFile, record.DaysLeft()));

        // 再編輯一次（再裁 1 秒）：快照不變、舊的錄音直接刪
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 1, 43)]), null);
        Assert.Equal(42, db.Meeting(id)!.DurationSeconds);
        Assert.Equal(record.Snapshot, db.EditRecord(id)!.Snapshot);
        Assert.Equal(audioBefore, File.ReadAllBytes(Path.Combine(paths.EditsAudio, $"{id}.wav")));

        // 還原：說明寫原本多長；句子、欄位、標記、說話者、校正建議、錄音跟原本一字不差
        Assert.True(controller.RequestRestoreEdit(id));
        Assert.Equal("・會議會回到編輯前的樣子（原本 00:59），錄音、逐字稿、標記重點、會議紀錄都換回來。\n・編輯之後對逐字稿、說話者、筆記的修改會不見。",
            controller.RestoreEditMessage(id));
        await controller.RestoreMeetingEdit(id);
        Assert.Empty(errors);
        Assert.Equal("已還原成編輯前的樣子", notices[^1]);
        Assert.Equal(before, Snapshot(id));
        Assert.Equal(audioBefore, File.ReadAllBytes(paths.AudioPath(db.Meeting(id)!)));
        Assert.Null(db.EditRecord(id));
        Assert.Empty(Directory.GetFiles(paths.EditsAudio));
        Assert.Contains(db.Search("閒聊"), h => h.Kind == SearchKind.Segment && h.MeetingId == id);
        Assert.Equal("還原編輯前", db.Read(d => d.Scalar("SELECT reason FROM notes_versions WHERE meeting_id = ? ORDER BY id DESC LIMIT 1", id)));
        Assert.False(controller.RequestRestoreEdit(id));
        Assert.Equal("這場會議沒有編輯過。編輯會議後 30 天內可以從這裡還原。", notices[^1]);
    }

    /// <summary>
    /// 合併兩場（R107.6、M§81.4）：先開的那場在前；另一場的句子、標記、參考文件複製過來，說話者照名字、聲紋對，那場移到垃圾桶；
    /// 錄音取樣率取高的、聲道取多的；還原後兩場都跟原本一樣、那場拿出垃圾桶
    /// </summary>
    [Fact]
    public async Task MergeAndRestore()
    {
        var controller = Controller("anthropic");
        var id = SeedTrimMeeting();
        // 早一點開的另一場：8 kHz 單聲道 37 秒，「小美」同名、說話者 1 的聲紋對不上
        var other = db.InsertMeeting(new Meeting
        {
            Title = "包裝會議（前半）", SourceFilename = "b.wav", MeetingDate = "2026-11-16", CreatedAt = "2026-11-16T01:00:00Z", DurationSeconds = 37,
            Language = "zh", UserNotes = "[00:10] 前半的筆記", Participants = "阿傑",
        }, "wav");
        var otherId = other.Id!.Value;
        WriteMono(paths.AudioPath(other), 37, 8000, 0.1f);
        db.SaveTranscript(otherId, [
            new Segment { MeetingId = otherId, Seq = 0, Start = 0, End = 10, Speaker = 1, Text = "前半一" },
            new Segment { MeetingId = otherId, Seq = 1, Start = 30, End = 36.88, Speaker = 2, Text = "前半二" },
        ], 37, 2, new Dictionary<int, SpeakerVoice> { [1] = new(OneHot(7), 10, "mix"), [2] = new(OneHot(8), 6.88, "mix") });
        db.RenameSpeaker(otherId, 2, "小美");
        db.AddBookmark(otherId, 12, "前半");
        var document = db.AddDocument(otherId, "議程.txt", DocumentKind.Text, ["議程"], false);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.DocumentPath(document))!);
        File.WriteAllText(paths.DocumentPath(document), "議程");
        var otherBefore = Snapshot(otherId);
        var before = Snapshot(id);
        db.SetMicPauses(id, [new MicPause(5, 9)]);
        db.SetMicPauses(otherId, [new MicPause(1, 2)]);

        await controller.ApplyMeetingEdit(id, new EditPlan([new(otherId, 0, 37), new(id, 0, 59)]), null);
        Assert.Empty(errors);
        // 麥克風暫停的標示（M§90.2）：編輯後時間對不上，兩場都拿掉
        Assert.Empty(db.MicPauses(id));
        Assert.Empty(db.MicPauses(otherId));
        Assert.Equal("已合併「包裝會議（前半）」，那場移到垃圾桶。會議紀錄正在重新整理", notices[^1]);
        var m = db.Meeting(id)!;
        Assert.Equal((96, "2026-11-16T01:00:00Z", "阿傑"), (m.DurationSeconds, m.CreatedAt, m.Participants));
        Assert.Equal("[00:10] 前半的筆記\n\n[00:45] 包裝\n[00:57] 預算\n沒有時間的一行\n[01:27] 結論", m.UserNotes);
        Assert.Equal(["前半一", "前半二", "開場", "包裝", "閒聊", "預算", "散會"], db.Segments(id).Select(s => s.Text));
        // 「小美」同名對到這場的 2；前半的說話者 1 聲紋對不上，接在後面變成說話者 3
        Assert.Equal([3, 2, 1, 2, 1, 2, 1], db.Segments(id).Select(s => s.Speaker ?? 0));
        Assert.Equal(["說話者 1", "小美", "說話者 3"], db.Speakers(id).Select(s => s.Name));
        Assert.Equal([12.0, 47, 67, 87], db.Bookmarks(id).Select(b => Math.Round(b.Time, 6)));
        var copied = db.Documents(id).Single();
        Assert.Equal("議程", File.ReadAllText(paths.DocumentPath(copied)));
        Assert.NotNull(db.Meeting(otherId)!.DeletedAt);
        Assert.Equal(otherBefore.Replace("|True", "|False"), Snapshot(otherId).Replace("|True", "|False"));
        Assert.Equal(JobKind.Summarize, db.LatestJob(id)!.Kind);
        // 錄音：16 kHz（取高的）單聲道 16 位元，長度 96 秒
        using (var reader = new WavReader(paths.AudioPath(m))) Assert.Equal((1, 16000, 96L * 16000), (reader.Channels, reader.SampleRate, reader.Frames));
        Assert.Equal([otherId], db.EditRecord(id)!.MergedIds);

        Assert.Contains("合併進來的「包裝會議（前半）」會從垃圾桶還原。", controller.RestoreEditMessage(id));
        // 重新整理還在排隊時不能還原（同編輯）
        Assert.False(controller.RequestRestoreEdit(id));
        Assert.Equal("正在處理這場會議，完成後才能編輯", notices[^1]);
        db.Write(d => d.Execute("DELETE FROM jobs"));
        await controller.RestoreMeetingEdit(id);
        Assert.Equal("已還原成編輯前的樣子，合併進來的會議已從垃圾桶拿出來", notices[^1]);
        Assert.Equal(before, Snapshot(id));
        Assert.Equal(otherBefore, Snapshot(otherId));
    }

    /// <summary>裁切加分成兩場（R107.5）：5～80、100～170 秒保留，在新時間軸的 50 秒切開 → 50＋95 秒；還原後分出去的那場移到垃圾桶</summary>
    [Fact]
    public async Task TrimSplitAndRestore()
    {
        var controller = Controller();
        var id = SeedSplitMeeting();
        var before = Snapshot(id);
        var plan = new EditPlan([new(id, 5, 80), new(id, 100, 170)]);
        await controller.ApplyMeetingEdit(id, plan, 50);
        Assert.Empty(errors);
        var created = db.MeetingRows().Select(r => r.Meeting).Single(r => r.Id != id);
        Assert.Equal((50, 95), (db.Meeting(id)!.DurationSeconds, created.DurationSeconds));
        using (var reader = new WavReader(paths.AudioPath(db.Meeting(id)!))) Assert.Equal(50L * 16000, reader.Frames);
        using (var reader = new WavReader(paths.AudioPath(created))) Assert.Equal(95L * 16000, reader.Frames);
        Assert.Equal([created.Id!.Value], db.EditRecord(id)!.SplitIds);
        Assert.Contains($"分出去的「{created.DisplayTitle}」會移到垃圾桶。", controller.RestoreEditMessage(id));

        await controller.RestoreMeetingEdit(id);
        Assert.Equal("已還原成編輯前的樣子，分出去的會議移到垃圾桶", notices[^1]);
        Assert.Equal(before, Snapshot(id));
        Assert.NotNull(db.Meeting(created.Id!.Value)!.DeletedAt);
    }

    /// <summary>剪過之後「重試」不能接著拿剪之前送上去的那一份，也不能照剪之前的秒數只轉一段（R107.12、M§81.1）；別場的不動</summary>
    [Fact]
    public async Task EditForgetsTheOldTranscription()
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var other = SeedTrimMeeting();
        foreach (var (meetingId, status, remote) in new[] { (id, JobStatus.Done, "done"), (id, JobStatus.Cancelled, "cancelled"), (id, JobStatus.Failed, "failed"), (other, JobStatus.Failed, "other") })
        {
            var job = db.Enqueue(meetingId, JobKind.Transcribe, $"{{\"until\":30,\"remoteId\":\"{remote}\",\"detected\":\"en\",\"detectedFrom\":\"zh\"}}");
            db.Finish(job.Id!.Value, status);
        }
        var plan = new EditPlan([new(id, 10, 59)]);
        Assert.Equal(["cancelled", "failed"], db.ApplyEdit(id, plan, null, "", null)!.ServerJobs);
        Assert.Null(db.LatestJob(id)!.Payload);
        Assert.NotNull(db.LatestJob(other)!.Payload);
        // 再剪一次：已經清掉了
        Assert.Empty(db.ApplyEdit(id, plan, null, "", null)!.ServerJobs);

        // 重試排的是一份全新的：整段轉、不接著拿伺服器上的
        controller.Retry(id);
        var retried = db.LatestJob(id)!;
        Assert.Equal((JobKind.Transcribe, JobStatus.Queued, null), (retried.Kind, retried.Status, retried.Payload));
        await Task.CompletedTask;
    }

    /// <summary>還原之後，編輯過那一份的整理失敗、重新轉錄不留著：狀態回到編輯前（M§81.3）</summary>
    [Fact]
    public async Task RestoreDropsTheJobsOfTheEditedMeeting()
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var other = SeedTrimMeeting();
        var before = db.Enqueue(id, JobKind.Transcribe).Id!.Value;
        db.Finish(before, JobStatus.Failed, "沒有網路");
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 10, 59)]), null);
        foreach (var (kind, payload) in new[] { (JobKind.Transcribe, "{\"remoteId\":\"edited\"}"), (JobKind.Clean, (string?)null), (JobKind.Summarize, null) })
            db.Finish(db.Enqueue(id, kind, payload).Id!.Value, JobStatus.Failed, "失敗");
        var failed = db.Enqueue(other, JobKind.Summarize).Id!.Value;
        db.Finish(failed, JobStatus.Failed);

        await controller.RestoreMeetingEdit(id);
        Assert.Empty(errors);
        Assert.Equal((before, JobStatus.Failed), (db.LatestJob(id)!.Id, db.LatestJob(id)!.Status));
        Assert.Null(db.LastJob(id, JobKind.Clean));
        Assert.Equal(failed, db.LatestJob(other)!.Id);
    }

    /// <summary>這次修正之前就編輯過的會議（快照沒有 lastJobId）：照編輯的時間分</summary>
    [Fact]
    public void RestoreOfAnOlderSnapshotUsesTheEditTime()
    {
        var id = SeedTrimMeeting();
        var before = db.Enqueue(id, JobKind.Summarize).Id!.Value;
        db.Finish(before, JobStatus.Done);
        db.ApplyEdit(id, new EditPlan([new(id, 10, 59)]), null, "", null);
        var after = db.Enqueue(id, JobKind.Summarize).Id!.Value;
        db.Finish(after, JobStatus.Failed);
        var snapshot = System.Text.Json.Nodes.JsonNode.Parse(db.EditRecord(id)!.Snapshot)!.AsObject();
        Assert.Equal(before, snapshot["lastJobId"]!.GetValue<long>());
        snapshot.Remove("lastJobId");
        db.Write(d =>
        {
            d.Execute("UPDATE meeting_edits SET snapshot = ?, created_at = '2026-12-20T03:00:00Z' WHERE meeting_id = ?", snapshot.ToJsonString(), id);
            d.Execute("UPDATE jobs SET created_at = '2026-12-20T02:59:59Z' WHERE id = ?", before);
            d.Execute("UPDATE jobs SET created_at = '2026-12-20T03:00:00Z' WHERE id = ?", after);
        });
        Assert.NotNull(db.RestoreEdit(id));
        Assert.Equal(before, db.LatestJob(id)!.Id);
    }

    /// <summary>合併清掉來自哪個分享、編輯後重新轉錄換掉會議語言：還原時放回編輯前的；以前存的快照沒有記，不動現在的</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestoreBringsBackLanguageAndShare(bool recorded)
    {
        var id = SeedTrimMeeting();
        var other = SeedTrimMeeting();
        var before = db.Meeting(id)!;
        (before.Language, before.LanguageSource, before.DetectedFrom, before.SharedId) = ("en", "detected", "zh", "share");
        db.UpdateMeeting(before);
        db.ApplyEdit(id, new EditPlan([new(id, 0, 59), new(other, 0, 20)]), null, "", null);
        Assert.Null(db.Meeting(id)!.SharedId);
        db.SetLanguage(id, MeetingLanguage.Ja, LanguageSource.Detected, MeetingLanguage.En);
        if (!recorded)
        {
            var snapshot = System.Text.Json.Nodes.JsonNode.Parse(db.EditRecord(id)!.Snapshot)!.AsObject();
            Assert.All(new[] { "language", "languageSource", "detectedFrom", "sharedId" }, key => Assert.True(snapshot.Remove(key)));
            db.Write(d => d.Execute("UPDATE meeting_edits SET snapshot = ? WHERE meeting_id = ?", snapshot.ToJsonString(), id));
        }
        Assert.NotNull(db.RestoreEdit(id));
        var after = db.Meeting(id)!;
        Assert.Equal(recorded ? ("en", "detected", "zh", "share") : ("ja", "detected", "en", null), (after.Language, after.LanguageSource, after.DetectedFrom, after.SharedId));
    }

    /// <summary>還沒有逐字稿、筆記的會議剪接、分成兩場不排整理（R107.7）：排了一定失敗；有筆記的照排</summary>
    [Fact]
    public async Task EditWithoutAnythingToSummarize()
    {
        var controller = Controller("anthropic");
        var id = SeedTrimMeeting();
        db.Write(d => d.Execute("DELETE FROM segments WHERE meeting_id = ?", id));
        db.UpdateUserNotes(id, "");
        db.AppendLiveSegment(id, 0, 1, "只有即時逐字稿");
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 0, 50)]), 20);
        Assert.Empty(errors);
        Assert.Equal("已分成兩場：「包裝會議（2）」", notices[^1]);
        Assert.All(db.MeetingRows(), r => Assert.Null(db.LatestJob(r.Id)));

        db.UpdateUserNotes(id, "要追的事");
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 0, 10)]), null);
        Assert.Equal("已編輯「包裝會議」。會議紀錄正在重新整理", notices[^1]);
        Assert.Equal(JobKind.Summarize, db.LatestJob(id)!.Kind);
    }

    /// <summary>轉錄失敗的會議編輯之後（R107.12）：有筆記也不自動整理，失敗和「重試」要留著；分出去的那場一樣看得到。還原時那場的工作不用做完</summary>
    [Fact]
    public async Task EditKeepsTheFailedTranscription()
    {
        var controller = Controller("anthropic");
        var id = SeedTrimMeeting();
        db.Write(d => d.Execute("DELETE FROM segments WHERE meeting_id = ?", id));
        db.UpdateUserNotes(id, "要追的事");
        db.Finish(db.Enqueue(id, JobKind.Transcribe, """{"remoteId":"before"}""").Id!.Value, JobStatus.Failed, "沒有網路", "offline");
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 0, 50)]), 20);
        Assert.Empty(errors);
        Assert.Equal("已分成兩場：「包裝會議（2）」", notices[^1]);
        Assert.Equal(2, db.MeetingRows().Count);
        Assert.All(db.MeetingRows(), r =>
        {
            var job = db.LatestJob(r.Id)!;
            Assert.Equal((JobKind.Transcribe, JobStatus.Failed, "沒有網路", "offline", null), (job.Kind, job.Status, job.Error, job.ErrorKind, job.Payload));
        });

        var split = db.MeetingRows().Single(r => r.Id != id).Id;
        db.Enqueue(split, JobKind.Transcribe);
        await controller.RestoreMeetingEdit(id);
        Assert.Equal(JobStatus.Cancelled, db.LatestJob(split)!.Status);
        Assert.Equal(JobStatus.Failed, db.LatestJob(id)!.Status);

        // 後面還有草稿紀錄（狀態不看草稿，M§21.3）：剪接後失敗還在；套用前不說會重新整理
        db.Finish(db.Enqueue(id, JobKind.Summarize, """{"draft":true}""").Id!.Value, JobStatus.Done);
        var editor = new MeetingEditor(controller, id);
        editor.Load();
        editor.SetEnd(20);
        Assert.DoesNotContain("會議紀錄", editor.ApplyMessage(true));
        await controller.ApplyMeetingEdit(id, editor.Plan, null);
        Assert.Equal((JobKind.Transcribe, JobStatus.Failed), (db.LatestJob(id)!.Kind, db.LatestJob(id)!.Status));
    }

    /// <summary>合併進還沒轉錄的那一場（M§81.1）：再剪一次失敗也還在、不整理；重試成功之後照舊整理。反過來合併的（還沒轉錄的在前面）也一樣</summary>
    [Fact]
    public async Task MergedUntranscribedStaysVisible()
    {
        var controller = Controller("anthropic");
        var id = SeedTrimMeeting();
        var other = SeedTrimMeeting();
        db.Write(d => d.Execute("DELETE FROM segments WHERE meeting_id = ?", other));
        db.Finish(db.Enqueue(other, JobKind.Transcribe).Id!.Value, JobStatus.Failed, "沒有網路");
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 0, 50), new(other, 0, 50)]), null);
        Assert.Equal((JobKind.Transcribe, JobStatus.Failed), (db.LatestJob(id)!.Kind, db.LatestJob(id)!.Status));
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 0, 80)]), null);
        Assert.Equal((JobKind.Transcribe, JobStatus.Failed), (db.LatestJob(id)!.Kind, db.LatestJob(id)!.Status));
        Assert.True(db.HasFailedTranscription(id));

        db.Finish(db.Enqueue(id, JobKind.Transcribe).Id!.Value, JobStatus.Done);
        Assert.False(db.HasFailedTranscription(id));
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 0, 40)]), null);
        Assert.Equal(JobKind.Summarize, db.LatestJob(id)!.Kind);

        var (untranscribed, transcribed) = (SeedTrimMeeting(), SeedTrimMeeting());
        db.Write(d => d.Execute("DELETE FROM segments WHERE meeting_id = ?", untranscribed));
        db.Finish(db.Enqueue(untranscribed, JobKind.Transcribe).Id!.Value, JobStatus.Failed, "沒有網路");
        await controller.ApplyMeetingEdit(untranscribed, new EditPlan([new(untranscribed, 0, 50), new(transcribed, 0, 50)]), null);
        Assert.NotEmpty(db.Segments(untranscribed));
        await controller.ApplyMeetingEdit(untranscribed, new EditPlan([new(untranscribed, 0, 80)]), null);
        Assert.Equal((JobKind.Transcribe, JobStatus.Failed), (db.LatestJob(untranscribed)!.Kind, db.LatestJob(untranscribed)!.Status));
        // 按了「重試」又沒成功：那一段還是沒轉錄。自己整理過就照舊
        RunTranscription(untranscribed, JobStatus.Cancelled);
        await controller.ApplyMeetingEdit(untranscribed, new EditPlan([new(untranscribed, 0, 78)]), null);
        Assert.Equal((JobKind.Transcribe, JobStatus.Cancelled), (db.LatestJob(untranscribed)!.Kind, db.LatestJob(untranscribed)!.Status));
        db.Finish(db.Enqueue(untranscribed, JobKind.Summarize).Id!.Value, JobStatus.Done);
        await controller.ApplyMeetingEdit(untranscribed, new EditPlan([new(untranscribed, 0, 76)]), null);
        Assert.Equal((JobKind.Summarize, JobStatus.Queued), (db.LatestJob(untranscribed)!.Kind, db.LatestJob(untranscribed)!.Status));
        Assert.Empty(errors);
    }

    /// <summary>真的開始跑過的轉錄（取消、失敗的那種）</summary>
    void RunTranscription(long id, JobStatus status, string? errorKind = null)
    {
        var job = db.Enqueue(id, JobKind.Transcribe).Id!.Value;
        Assert.Equal(job, db.ClaimNext(JobLane.Transcribe)!.Id);
        db.Finish(job, status, status == JobStatus.Failed ? "失敗" : null, errorKind);
    }

    /// <summary>
    /// 比方案的單場上限長而沒轉錄的（R174.3、M§146）：剪短、分成兩場之後自己再轉，不用再按「重試」；
    /// 已經有逐字稿的不會自己換掉（合併進轉錄過的會議、重新轉錄被拒絕）
    /// </summary>
    [Fact]
    public async Task ShortenedRecordingIsTranscribedAgain()
    {
        var tooLong = new ServerTranscriber.TooLongException("").LogSummary;
        Assert.Equal(AppDatabase.TooLong, tooLong);
        var controller = Controller("anthropic");
        long Untranscribed()
        {
            var meeting = SeedTrimMeeting();
            db.Write(d => d.Execute("DELETE FROM segments WHERE meeting_id = ?", meeting));
            RunTranscription(meeting, JobStatus.Failed, tooLong);
            return meeting;
        }
        (JobKind, JobStatus, string?) Latest(long meeting) => (db.LatestJob(meeting)!.Kind, db.LatestJob(meeting)!.Status, db.LatestJob(meeting)!.Payload);

        // 套用前先說的跟真的會排的一樣（同 Mac 的 testSaysItWillTranscribe）
        bool Says(long meeting, long? with = null, double? cut = null)
        {
            var editor = new MeetingEditor(controller, meeting);
            editor.Load();
            if (with is long w) editor.Merge(db.Meeting(w)!);
            else editor.SetEnd(50);
            if (cut is double at) { editor.Seek(at); editor.ToggleCut(); }
            Assert.Equal(cut, editor.Cut);
            return editor.ApplyMessage(true).Contains("套用後會開始轉錄。");
        }

        // 6.4.0 編輯過、後面多了一個失敗的整理也算；有筆記也一樣先轉錄，不排整理
        var id = Untranscribed();
        db.Finish(db.Enqueue(id, JobKind.Summarize).Id!.Value, JobStatus.Failed, "還沒有逐字稿");
        Assert.True(Says(id));
        Assert.True(Says(id, cut: 20));
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 0, 50)]), null);
        Assert.Equal("已編輯「包裝會議」。正在轉錄", notices[^1]);
        Assert.Equal((JobKind.Transcribe, JobStatus.Queued, null), Latest(id));

        // 分成兩場：兩場都轉
        db.Finish(db.ClaimNext(JobLane.Transcribe)!.Id!.Value, JobStatus.Failed, "太長", tooLong);
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 0, 50)]), 20);
        Assert.Equal("已分成兩場：「包裝會議（2）」。正在轉錄", notices[^1]);
        Assert.Equal(2, db.MeetingRows().Count);
        Assert.All(db.MeetingRows(), r => Assert.Equal((JobKind.Transcribe, JobStatus.Queued, null), Latest(r.Id)));

        // 已經有逐字稿的：重新轉錄被拒絕的照舊重新整理；合併進轉錄過的留著「轉錄失敗」和「重試」
        var done = SeedTrimMeeting();
        db.Write(d => d.Execute("UPDATE jobs SET status = 'done' WHERE status = 'queued'"));   // 前面排的先當作做完，這一場才輪得到
        RunTranscription(done, JobStatus.Failed, tooLong);
        Assert.False(Says(done));
        await controller.ApplyMeetingEdit(done, new EditPlan([new(done, 0, 40)]), null);
        Assert.Equal((JobKind.Summarize, JobStatus.Queued, null), Latest(done));
        var (transcribed, other) = (SeedTrimMeeting(), Untranscribed());
        Assert.False(Says(transcribed, other));
        await controller.ApplyMeetingEdit(transcribed, new EditPlan([new(transcribed, 0, 50), new(other, 0, 50)]), null);
        Assert.Equal((JobKind.Transcribe, JobStatus.Failed, null), Latest(transcribed));

        // 切在一句話中間：那一句照開始分在前面那場（不是照中點），後面那場就沒有逐字稿了；切在第一句中間的話兩場都有
        bool SplitSays(double cut, params double[] starts)
        {
            var meeting = SeedSentences(50, starts);
            db.Finish(db.Enqueue(meeting, JobKind.Transcribe).Id!.Value, JobStatus.Failed, "太長", tooLong);   // 沒有開始過的：之前合併進來、還沒轉錄的那一部分
            var says = Says(meeting, cut: cut);
            var editor = new MeetingEditor(controller, meeting);
            editor.Load();
            editor.SetEnd(50);
            editor.Seek(cut);
            editor.ToggleCut();
            Assert.Equal(says, db.ApplyEdit(meeting, editor.Plan, editor.PlanCut, "（2）", null)!.Retranscribe.Count > 0);
            return says;
        }
        Assert.True(SplitSays(15, 0, 10));
        Assert.False(SplitSays(5, 0, 20));
        Assert.Empty(errors);
    }

    /// <summary>每一句接著下一句、最後一句到結尾：「第 i 句」</summary>
    long SeedSentences(int seconds, params double[] starts)
    {
        var id = db.InsertMeeting(new Meeting
        {
            Title = "週會", SourceFilename = "週會.wav", MeetingDate = "2026-12-24", DurationSeconds = seconds, TemplateId = "general", Source = "recording",
        }, "m4a").Id!.Value;
        SaveSentences(id, seconds, starts);
        return id;
    }

    void SaveSentences(long id, int seconds, double[] starts) => db.SaveTranscript(id, starts.Select((start, i) => new Segment
    {
        MeetingId = id, Seq = i, Start = start, End = i + 1 < starts.Length ? starts[i + 1] : seconds, Speaker = 1, Text = $"第{i}句",
    }).ToList(), seconds, 1);

    /// <summary>逐字稿右鍵的「從這裡分成兩場…」：切點是那一句的開始四捨五入到 0.01 秒，進位的（12.3456 → 12.35）比開始晚，那一句和它的標記照樣到後面那場（同 Mac 的 SplitAtSentenceTests）</summary>
    [Theory]
    [InlineData(12.3456)]
    [InlineData(12.35)]
    [InlineData(12.3449)]
    [InlineData(599.9951)]
    public async Task TranscriptSplitTakesTheSentence(double start)
    {
        var controller = Controller();
        var id = SeedSentences(700, 0, start, start + 8);
        db.AddBookmark(id, start, "第1句");
        await controller.SplitMeeting(id, db.Segments(id)[1].Id!.Value);
        Assert.Empty(errors);
        var split = db.MeetingRows().Single(r => r.Id != id).Id;
        Assert.Equal(["第0句"], db.Segments(id).Select(s => s.Text));
        Assert.Equal(["第1句", "第2句"], db.Segments(split).Select(s => s.Text));
        Assert.InRange(db.Segments(split)[0].Start, 0, 0.0051);
        Assert.Empty(db.Bookmarks(id));
        Assert.Equal(["第1句"], db.Bookmarks(split).Select(b => b.Label));
    }

    /// <summary>編輯畫面的「從這句分成兩場」：前面刪過一段時，切點和句子各自換算到新的時間軸，會差在最後一位小數</summary>
    [Fact]
    public void EditorSplitTakesTheSentence()
    {
        var controller = Controller();
        foreach (var deleted in Enumerable.Range(1, 6))
            foreach (var at in new[] { 7, 8, 9 })
            {
                var id = SeedSentences(90, [.. Enumerable.Range(0, 12).Select(i => i * 7.31 + 0.1)]);
                var editor = new MeetingEditor(controller, id);
                editor.Load();
                editor.DeleteLines([editor.Lines[deleted]]);
                editor.CutAt(editor.Lines[at].Start);
                var split = db.ApplyEdit(id, editor.Plan, editor.PlanCut, "（2）", null)!.Created!.Id!.Value;
                Assert.Equal($"第{at}句", db.Segments(split)[0].Text);
                Assert.Equal($"第{(deleted == at - 1 ? at - 2 : at - 1)}句", db.Segments(id)[^1].Text);
            }
    }

    /// <summary>重新轉錄取消、失敗過的（R107.12）：原本那份逐字稿是完整的，剪接、分成兩場、合併都照舊整理，不然紀錄裡還是剪掉的內容；套用前也說會重新整理</summary>
    [Theory]
    [InlineData("cancelled")]
    [InlineData("failed")]
    public async Task UnfinishedRetranscriptionStillSummarizes(string how)
    {
        var status = how == "cancelled" ? JobStatus.Cancelled : JobStatus.Failed;
        var controller = Controller("anthropic");
        var (id, other, normal) = (SeedTrimMeeting(), SeedTrimMeeting(), SeedTrimMeeting());
        foreach (var meeting in new[] { id, other, normal }) RunTranscription(meeting, JobStatus.Done);
        foreach (var meeting in new[] { id, other }) RunTranscription(meeting, status);
        Assert.False(db.HasFailedTranscription(id));
        var editor = new MeetingEditor(controller, id);
        editor.Load();
        editor.SetEnd(40);
        Assert.Contains("會議紀錄會重新整理", editor.ApplyMessage(true));

        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 0, 40)]), 20);
        var created = db.MeetingRows().Select(r => r.Id).Except([id, other, normal]).Single();
        foreach (var meeting in new[] { id, created })
            Assert.Equal((JobKind.Summarize, JobStatus.Queued), (db.LatestJob(meeting)!.Kind, db.LatestJob(meeting)!.Status));
        // 合併進正常的那場：不會把「已取消」帶過去
        await controller.ApplyMeetingEdit(normal, new EditPlan([new(normal, 0, 50), new(other, 0, 50)]), null);
        Assert.Equal((JobKind.Summarize, JobStatus.Queued), (db.LatestJob(normal)!.Kind, db.LatestJob(normal)!.Status));
        Assert.Empty(errors);
    }

    /// <summary>沒人說話的錄音整段都轉過了：不管合併進來還是合併別場，都照舊整理，不會變成「轉錄失敗」</summary>
    [Fact]
    public async Task SilentRecordingCountsAsTranscribed()
    {
        var controller = Controller("anthropic");
        var (id, silent, other, another) = (SeedTrimMeeting(), SeedTrimMeeting(), SeedTrimMeeting(), SeedTrimMeeting());
        foreach (var meeting in new[] { silent, another })
        {
            db.Write(d => d.Execute("DELETE FROM segments WHERE meeting_id = ?", meeting));
            RunTranscription(meeting, JobStatus.Failed, new WhisperException(WhisperErrorKind.Empty).LogSummary);
            Assert.False(db.HasFailedTranscription(meeting));
        }
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 0, 50), new(silent, 0, 50)]), null);
        await controller.ApplyMeetingEdit(another, new EditPlan([new(another, 0, 50), new(other, 0, 50)]), null);
        foreach (var meeting in new[] { id, another })
            Assert.Equal((JobKind.Summarize, JobStatus.Queued), (db.LatestJob(meeting)!.Kind, db.LatestJob(meeting)!.Status));
        Assert.Empty(errors);
    }

    /// <summary>最後一次編輯 30 天後清掉快照和編輯前的錄音（R107.8）；沒人用的檔（會議永久刪除了）一起刪</summary>
    [Fact]
    public async Task PurgeExpiredEdits()
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        await controller.ApplyMeetingEdit(id, new EditPlan([new(id, 2, 50)]), null);
        var kept = Path.Combine(paths.EditsAudio, $"{id}.wav");
        var orphan = Path.Combine(paths.EditsAudio, "999.m4a");
        File.WriteAllText(orphan, "x");
        db.AgeEdit(id, 29);
        controller.PurgeExpiredEdits();
        Assert.NotNull(db.EditRecord(id));
        Assert.Equal(1, db.EditRecord(id)!.DaysLeft());
        Assert.True(File.Exists(kept));
        Assert.False(File.Exists(orphan));
        db.AgeEdit(id, 31);
        controller.PurgeExpiredEdits();
        Assert.Null(db.EditRecord(id));
        Assert.False(File.Exists(kept));
    }

    /// <summary>不能編輯的時候說原因（R107.1）：垃圾桶裡、有工作在排</summary>
    [Fact]
    public void EditProblems()
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        Assert.True(controller.RequestEditMeeting(id));
        db.Enqueue(id, JobKind.Correct);
        Assert.False(controller.RequestEditMeeting(id));
        Assert.Equal("正在處理這場會議，完成後才能編輯", notices[^1]);
        db.Write(d => d.Execute("DELETE FROM jobs"));
        db.SetTrashed(id, true);
        Assert.False(controller.RequestEditMeeting(id));
        Assert.Equal("垃圾桶裡的會議要先還原才能操作", notices[^1]);
        Assert.Equal("", controller.EditProblem(12345));
    }

    /// <summary>照片段依序讀（M§81.2）：換取樣率、補安靜（沒有錄音、錄音比片段短），長度是每段 round(長度 × 取樣率) 的和；可以跳到中間</summary>
    [Fact]
    public void PlanStreamResamplesAndFillsSilence()
    {
        var a = Path.Combine(home.Path, "a.wav");
        WriteMono(a, 2, 8000, 0.5f);
        using var reader = new AudioEdit.WavPcmReader(a);
        var plan = new EditPlan([new(1, 0, 1), new(2, 0, 0.5), new(1, 1.5, 2.5)]);
        using var stream = new PlanPcmStream(plan, id => id == 1 ? reader : null, 16000, 2);
        Assert.Equal(16000 + 8000 + 16000, stream.TotalFrames);
        var all = new List<float>();
        var buffer = new float[3000 * 2];
        int n;
        while ((n = stream.Read(buffer, 3000)) > 0) all.AddRange(buffer[..(n * 2)]);
        Assert.Equal(40000 * 2, all.Count);
        // 第一段有聲音、兩個聲道一樣；第二段（沒有錄音）安靜；第三段後半（錄音只到 2 秒）安靜
        Assert.True(all.Skip(2000 * 2).Take(2000).All(v => v > 0.05f));
        Assert.Equal(all[4000], all[4001]);
        Assert.True(all.Skip(16000 * 2).Take(8000 * 2).All(v => v == 0));
        Assert.True(all.Skip((24000 + 9000) * 2).All(v => v == 0));
        Assert.Contains(all.Skip(24000 * 2).Take(6000 * 2), v => v > 0.05f);
        stream.Seek(1.25);
        Assert.Equal(1.25, stream.Position, 6);
        Assert.Equal(1000, stream.Read(buffer, 1000));
        Assert.True(buffer.Take(2000).All(v => v == 0));
    }

    /// <summary>編輯畫面的狀態（M§81.5）：把手、刪掉的段落、切點換成片段；合併、取消合併；摘要和套用前的說明</summary>
    [Fact]
    public void EditorState()
    {
        var controller = Controller();
        var id = SeedTrimMeeting();
        var editor = new MeetingEditor(controller, id);
        editor.Load();
        Assert.Equal((59.0, 0.0, 59.0, false), (editor.Total, editor.Start, editor.End, editor.HasChanges));
        Assert.Equal("包裝會議・原本 00:59", editor.Subtitle);
        Assert.Equal(("剩 00:59", "（拖兩端的把手裁切，或在波形上選一段刪掉）"), editor.Summary);
        Assert.Equal([("說話者 1", 1), ("小美", 2)], editor.Legend());
        editor.SetStart(2);
        editor.SetEnd(55);
        editor.SetSelection((30, 20));
        editor.DeleteSelection();
        Assert.Null(editor.Selection);
        Assert.Equal([(id, 2.0, 20.0), (id, 30.0, 55.0)], editor.Plan.Pieces.Select(p => (p.MeetingId, p.Start, p.End)));
        Assert.Equal(("剩 00:43", "（刪掉 00:16、2 句、0 個標記重點）".Replace("、0 個標記重點", "")), editor.Summary);
        Assert.Equal(2, editor.RemovedLines);
        Assert.Equal(
            "・會議從 00:59 變成 00:43：裁掉開頭 00:02，結尾 00:04，刪掉中間 1 段（00:10）。\n・刪掉 2 句逐字稿；我的筆記都留著。\n" +
            "・會議紀錄要重新整理：設定好整理工具後按「重新整理」。\n・30 天內可以從「更多」還原成編輯前的樣子。", editor.ApplyMessage(false));
        // 切點：不能在刪掉的段落裡、不能太靠近把手
        editor.CutAt(25);
        Assert.Null(editor.Cut);
        editor.CutAt(40);
        Assert.Equal(28.0, editor.PlanCut);
        Assert.Equal(("分成兩場：00:28 和 00:15", "（刪掉 00:16、2 句）"), editor.Summary);
        // 逐字稿的句子：刪掉、恢復
        var line = editor.Lines.Single(l => l.Text == "開場");
        editor.DeleteLines([line]);
        Assert.False(editor.Kept(line.Mid));
        editor.RestoreLines([line]);
        Assert.True(editor.Kept(line.Mid));
        editor.ToggleCut();
        Assert.Null(editor.Cut);
        // 合併：先開的那場在前，這場的裁切變成刪掉的段落；取消合併回到把手
        var other = db.InsertMeeting(new Meeting { Title = "前一場", SourceFilename = "b.wav", MeetingDate = "2026-11-15", CreatedAt = "2026-11-15T01:00:00Z", DurationSeconds = 30 }, null);
        Assert.Equal([other.Id!.Value], controller.MergeCandidates(id).Near.Select(r => r.Id));
        editor.Merge(other);
        Assert.Equal((89.0, 0.0, 89.0), (editor.Total, editor.Start, editor.End));
        Assert.Equal([(30.0, 32.0), (50.0, 60.0), (85.0, 89.0)], editor.Deleted);
        Assert.Equal([(other.Id!.Value, 0.0, 30.0), (id, 2.0, 20.0), (id, 30.0, 55.0)], editor.Plan.Pieces.Select(p => (p.MeetingId, p.Start, p.End)));
        Assert.Equal("包裝會議・原本 00:59（合併「前一場」00:30）", editor.Subtitle);
        Assert.Equal(("合併後 01:13", "（「前一場」00:30＋這場 00:43）"), editor.Summary);
        // 對調先後（R107.11、GitHub #43）：各場的刪掉的段落跟著那場走；再對調一次回到原本的樣子
        editor.SwapMergeOrder();
        Assert.Equal([id, other.Id!.Value], editor.Parts.Select(p => p.Id));
        Assert.Equal([(0.0, 2.0), (20.0, 30.0), (55.0, 59.0)], editor.Deleted);
        Assert.Equal([(id, 2.0, 20.0), (id, 30.0, 55.0), (other.Id!.Value, 0.0, 30.0)], editor.Plan.Pieces.Select(p => (p.MeetingId, p.Start, p.End)));
        Assert.Equal(("合併後 01:13", "（這場 00:43＋「前一場」00:30）"), editor.Summary);
        Assert.Equal("包裝會議・原本 00:59（合併「前一場」00:30）", editor.Subtitle);
        editor.SwapMergeOrder();
        Assert.Equal([(30.0, 32.0), (50.0, 60.0), (85.0, 89.0)], editor.Deleted);
        Assert.Equal([(other.Id!.Value, 0.0, 30.0), (id, 2.0, 20.0), (id, 30.0, 55.0)], editor.Plan.Pieces.Select(p => (p.MeetingId, p.Start, p.End)));
        // 把手裁進兩場：外面的部分變成那場的刪掉的段落，把手回到兩端；播放頭留在同一場的同一個時間
        editor.SetStart(10);
        editor.SetEnd(80);
        editor.Seek(40);
        editor.SwapMergeOrder();
        Assert.Equal((89.0, 0.0, 89.0, 10.0), (editor.Total, editor.Start, editor.End, editor.Playhead));
        Assert.Equal([(0.0, 2.0), (20.0, 30.0), (50.0, 69.0)], editor.Deleted);
        Assert.Equal([(id, 2.0, 20.0), (id, 30.0, 50.0), (other.Id!.Value, 10.0, 30.0)], editor.Plan.Pieces.Select(p => (p.MeetingId, p.Start, p.End)));
        editor.SwapMergeOrder();
        Assert.Equal([(0.0, 10.0), (30.0, 32.0), (50.0, 60.0), (80.0, 89.0)], editor.Deleted);
        Assert.Equal(40.0, editor.Playhead);
        editor.Unmerge();
        Assert.Equal((59.0, 2.0, 50.0), (editor.Total, editor.Start, editor.End));
        Assert.Equal([(20.0, 30.0)], editor.Deleted);
    }

    // MARK: 刪除一句（R89、M§63、D171）

    /// <summary>刪掉說話者 2 唯一的一句：段落、搜尋索引、校正建議都拿掉，seq 連續，說話者 2 拿掉；復原後整份資料跟刪之前一樣</summary>
    [Fact]
    public void DeleteSegmentAndUndo()
    {
        var controller = Controller();
        var id = db.InsertMeeting(new Meeting { Title = "刪一句", SourceFilename = "a.wav" }, null).Id!.Value;
        db.SaveTranscript(id, [
            new Segment { MeetingId = id, Seq = 0, Start = 0, End = 5, Speaker = 1, Text = "第一句" },
            new Segment { MeetingId = id, Seq = 1, Start = 5, End = 10, Speaker = 1, Text = "第二句" },
            new Segment { MeetingId = id, Seq = 2, Start = 10, End = 12.75, Speaker = 2, Text = "第三句是很長的一句話，超過十二個字", LowConfidence = true, Channel = 1 },
            new Segment { MeetingId = id, Seq = 3, Start = 12.75, End = 20, Speaker = 1, Text = "第四句" },
        ], 20, 2, new Dictionary<int, SpeakerVoice> { [1] = new(OneHot(1), 15, "mix"), [2] = new(OneHot(2), 3, "mic") });
        db.RenameSpeaker(id, 2, "小陳");
        var target = db.Segments(id)[2];
        db.SaveCorrections(id, [new Correction { MeetingId = id, SegmentId = target.Id!.Value, Original = "第三", Suggestion = "第參", Reason = "用字" }]);
        string Dump() => string.Join("\n", new[] { "segments", "speakers", "corrections" }
            .Select(t => string.Join(";", db.Read(d => d.Query($"SELECT * FROM {t} ORDER BY rowid")).Select(r => string.Join(",", r.Columns.Select(c => c.Value switch
            {
                byte[] b => Convert.ToBase64String(b),
                _ => Convert.ToString(c.Value, System.Globalization.CultureInfo.InvariantCulture),
            })))))
            .Append(string.Join(";", db.Read(d => d.Query("SELECT rowid, meeting_id, kind, ref, text FROM search ORDER BY rowid")).Select(r => string.Join(",", r.Columns.Select(c => c.Value))))));
        var before = Dump();

        controller.DeleteSegment(id, target.Id!.Value);
        Assert.Empty(errors);
        Assert.Equal("已刪除這句。要復原的話，在逐字稿按右鍵選「復原」。", notices[^1]);
        Assert.Equal(["第一句", "第二句", "第四句"], db.Segments(id).Select(s => s.Text));
        Assert.Equal([0, 1, 2], db.Segments(id).Select(s => s.Seq));
        Assert.Empty(db.Corrections(id));
        Assert.DoesNotContain(db.Search("第三句"), h => h.Kind == SearchKind.Segment);
        Assert.Equal([1], db.Speakers(id).Select(s => s.Idx));
        Assert.Equal("刪除一句「第三句是很長的一句話，超…」", db.SpeakerUndoLabel(id));

        // 快照照 Mac 的鍵（Codable 的屬性名稱；沒有值的選填欄位不寫）
        var json = (string)db.Read(d => d.Scalar("SELECT snapshot FROM speaker_undo WHERE meeting_id = ?", id))!;
        var deleted = JsonDocument.Parse(json).RootElement.GetProperty("deletedMany").GetProperty("lines")[0];
        Assert.Equal(["id", "meetingId", "seq", "start", "end", "text", "lowConfidence", "speaker", "kind", "channel", "speakerManual"],
            deleted.GetProperty("segment").EnumerateObject().Select(p => p.Name));
        Assert.Equal(12.75, deleted.GetProperty("segment").GetProperty("end").GetDouble());
        Assert.Equal(["id", "meetingId", "segmentId", "original", "suggestion", "reason", "status", "createdAt"],
            deleted.GetProperty("corrections")[0].EnumerateObject().Select(p => p.Name));

        controller.UndoSpeakerEdit(id);
        Assert.Equal("已復原：刪除一句「第三句是很長的一句話，超…」", notices[^1]);
        Assert.Equal(before, Dump());
        controller.UndoSpeakerEdit(id);
        Assert.StartsWith("沒有可以復原的", notices[^1]);

        // 沒辨識說話者的會議也能刪；垃圾桶裡的不能刪
        var plain = db.InsertMeeting(new Meeting { Title = "沒有說話者", SourceFilename = "b.wav" }, null).Id!.Value;
        db.SaveTranscript(plain, [new Segment { MeetingId = plain, Seq = 0, End = 3, Text = "甲" }, new Segment { MeetingId = plain, Seq = 1, Start = 3, End = 6, Text = "乙" }], 6, 0);
        controller.DeleteSegment(plain, db.Segments(plain)[0].Id!.Value);
        Assert.Equal(["乙"], db.Segments(plain).Select(s => s.Text));
        Assert.Equal([0], db.Segments(plain).Select(s => s.Seq));
        db.SetTrashed(plain, true);
        controller.DeleteSegment(plain, db.Segments(plain)[0].Id!.Value);
        Assert.Equal("垃圾桶裡的會議要先還原才能操作", notices[^1]);
        Assert.Single(db.Segments(plain));
        db.SetTrashed(plain, false);

        // 刪光了：「復原」在畫面上，不提示去按右鍵；復原得回來
        var (told, whole) = (notices.Count, Dump());
        Assert.True(controller.DeleteSegment(plain, db.Segments(plain)[0].Id!.Value));
        Assert.True(controller.DeleteSegments(id, [.. db.Segments(id).Select(s => s.Id!.Value)]));
        Assert.Equal(told, notices.Count);
        Assert.Empty(db.Segments(id));
        Assert.Equal("刪除 4 句", MeetingDetail.Load(db, id)!.SpeakerUndoLabel);
        controller.UndoSpeakerEdit(id);
        controller.UndoSpeakerEdit(plain);
        Assert.Equal(whole, Dump());
    }

    /// <summary>
    /// Mac 存的快照（Swift 的 JSONEncoder：鍵的順序不固定、斜線跳脫、整數的秒數沒有小數點）Windows 也能復原：
    /// 2026-11-16 用跟 Mac 的 SpeakerSnapshot 同樣的 Codable 結構產生
    /// </summary>
    [Fact]
    public void UndoMacDeletedSnapshot()
    {
        const string mac = """{"segments":[{"speaker":1,"manual":false,"id":1},{"id":2,"speaker":1,"manual":false},{"id":3,"speaker":2,"manual":true},{"id":4,"speaker":1,"manual":false}],"deleted":{"segment":{"kind":"final","lowConfidence":true,"meetingId":1,"start":10,"seq":2,"id":3,"text":"第三句\/有斜線","speaker":2,"speakerManual":true,"end":12.75},"corrections":[{"createdAt":"2026-11-16T01:00:00Z","meetingId":1,"id":7,"original":"第三","suggestion":"第參","segmentId":3,"reason":"用字","status":"pending"}]},"speakers":[{"name":"說話者 1","audioSource":"mix","speechSeconds":12.5,"idx":1,"nameSource":"default","embedding":"AACAPw=="},{"name":"小陳","speechSeconds":3,"idx":2,"nameSource":"manual","audioSource":"mic"}]}""";
        var id = db.InsertMeeting(new Meeting { Title = "Mac 刪的", SourceFilename = "a.wav" }, null).Id!.Value;
        Assert.Equal(1, id);
        // Mac 刪掉第 3 句之後的樣子：段落 1、2、4（seq 0～2），只剩說話者 1
        db.SaveTranscript(id, [
            new Segment { MeetingId = id, Seq = 0, Start = 0, End = 5, Speaker = 1, Text = "第一句" },
            new Segment { MeetingId = id, Seq = 1, Start = 5, End = 10, Speaker = 1, Text = "第二句" },
            new Segment { MeetingId = id, Seq = 2, Start = 10, End = 12.75, Speaker = 1, Text = "暫時" },
            new Segment { MeetingId = id, Seq = 3, Start = 12.75, End = 20, Speaker = 1, Text = "第四句" },
        ], 20, 1);
        db.Write(d =>
        {
            d.Execute("DELETE FROM search WHERE rowid = 3");
            d.Execute("DELETE FROM segments WHERE id = 3");
            d.Execute("UPDATE segments SET seq = 2 WHERE id = 4");
            d.Execute("INSERT INTO speaker_undo (meeting_id, snapshot, label, created_at) VALUES (?, ?, ?, ?)", id, mac, "刪除一句「第三句/有斜線」", Clock.Now());
        });
        Assert.True(db.UndoSpeakerEdit(id));
        var segments = db.Segments(id);
        Assert.Equal(["第一句", "第二句", "第三句/有斜線", "第四句"], segments.Select(s => s.Text));
        Assert.Equal([0, 1, 2, 3], segments.Select(s => s.Seq));
        Assert.Equal((3L, 10.0, 12.75, 2, true, true, (int?)null), (segments[2].Id!.Value, segments[2].Start, segments[2].End, segments[2].Speaker!.Value,
            segments[2].LowConfidence, segments[2].SpeakerManual, segments[2].Channel));
        var correction = db.Corrections(id).Single();
        Assert.Equal((7L, 3L, "第三", "第參", "pending", "2026-11-16T01:00:00Z"), (correction.Id!.Value, correction.SegmentId, correction.Original, correction.Suggestion,
            correction.Status, correction.CreatedAt));
        Assert.Equal(["說話者 1", "小陳"], db.Speakers(id).Select(s => s.Name));
        Assert.Contains(db.Search("有斜線"), h => h.Kind == SearchKind.Segment && h.Ref == 3);
    }

    /// <summary>只刪一句：精簡版、只說這一句的人的聲紋和人物也記在復原裡（R182.5，同 Mac 的 testDeleteOneSentenceAndUndo）</summary>
    [Fact]
    public void DeleteOneSentenceAndUndo()
    {
        var id = SeedSpeakerDeleteMeeting();
        db.RenameSpeaker(id, 3, "小華");
        db.LearnVoiceprint(id, 3, "小華");
        var target = db.Segments(id)[5].Id!.Value;
        db.SaveCleanLines(id, new Dictionary<long, string> { [target] = "好" });
        db.SaveCorrections(id, [new Correction { MeetingId = id, SegmentId = target, Original = "好的", Suggestion = "好啊", Reason = "用字" }]);
        var before = SpeakerDeleteDump();
        Assert.True(db.DeleteSegment(id, target, "刪除一句「好的」"));
        Assert.Equal(Enumerable.Range(0, 7), db.Segments(id).Select(s => s.Seq));
        Assert.Equal([1, 2], db.Speakers(id).Select(s => s.Idx));
        Assert.Empty(db.CleanLines(id));
        Assert.False(db.DeleteSegment(id, target, "再刪一次"));
        Assert.Equal("刪除一句「好的」", db.SpeakerUndoLabel(id));
        Assert.True(db.UndoSpeakerEdit(id));
        Assert.Equal(before, SpeakerDeleteDump());
    }

    /// <summary>「檢查可能聽錯的字」跑到一半刪了句子：那一句的建議跳過，其他的照樣存（同 Mac）</summary>
    [Fact]
    public void CorrectionsSkipSentencesDeletedMeanwhile()
    {
        var id = SeedSpeakerDeleteMeeting();
        var segments = db.Segments(id);
        var found = new[] { 3, 2, 0 }.Select(i => new Correction { MeetingId = id, SegmentId = segments[i].Id!.Value, Original = $"原{i}", Suggestion = "改", Reason = "" }).ToList();
        db.DeleteSegments(id, [segments[3].Id!.Value, segments[4].Id!.Value], "刪除 2 句");
        Assert.Equal(2, db.SaveCorrections(id, found));
        Assert.Equal(["原2", "原0"], db.Corrections(id).Select(c => c.Original));
    }

    // MARK: 刪除一位說話者的所有句子（R171、M§144、D279）

    /// <summary>
    /// 三位說話者：電視（說話者 2）說了第 2、4、5 句，取名「電視」、存了聲紋、有校正建議和精簡版（同 Mac 的 SpeakerDeleteTests.makeMeeting，
    /// 兩邊的快照才會一模一樣）。fixedTimes：校正建議、聲紋、人物的時間固定，拿來跟 Mac 存的快照比
    /// </summary>
    long SeedSpeakerDeleteMeeting(bool fixedTimes = false)
    {
        var id = db.InsertMeeting(new Meeting { Title = "測試會議", SourceFilename = "a.wav" }, null).Id!.Value;
        (int? Speaker, string Text)[] lines = [(1, "大家好"), (2, "今天天氣晴"), (1, "我們開始"), (2, "插播一則廣告"), (2, "廣告後回來"), (3, "好的"), (null, "（雜音）"), (1, "散會")];
        db.SaveTranscript(id, lines.Select((l, i) => new Segment
        {
            MeetingId = id, Seq = i, Start = i * 5, End = i * 5 + 5, Text = l.Text, LowConfidence = i == 3, Speaker = l.Speaker,
            Channel = i == 4 ? 1 : null, SpeakerManual = i == 4,
        }).ToList(), 40, 3, new Dictionary<int, SpeakerVoice> { [1] = new(OneHot(0), 20, "mix"), [2] = new(OneHot(1), 20, "mix"), [3] = new(OneHot(2), 20, "mix") });
        db.RenameSpeaker(id, 1, "小明");
        db.LearnVoiceprint(id, 1, "小明");
        db.RenameSpeaker(id, 2, "電視");
        db.LearnVoiceprint(id, 2, "電視");
        var segments = db.Segments(id);
        db.SaveCorrections(id, [
            new Correction { MeetingId = id, SegmentId = segments[3].Id!.Value, Original = "廣告", Suggestion = "廣播", Reason = "同音" },
            new Correction { MeetingId = id, SegmentId = segments[2].Id!.Value, Original = "開始", Suggestion = "開場", Reason = "用字" },
        ]);
        db.SaveCleanLines(id, new Dictionary<long, string> { [segments[1].Id!.Value] = "天氣晴", [segments[0].Id!.Value] = "大家好" });
        if (fixedTimes)
            db.Write(d => { foreach (var t in new[] { "corrections", "voiceprints", "people" }) d.Execute($"UPDATE {t} SET created_at = '2026-12-22T00:00:00Z'"); });
        return id;
    }

    /// <summary>刪除牽涉的每張表，整份排好轉成文字（復原後要一字不差）。說話者照會議、編號排：復原說話者的調整本來就是整場刪掉重新放回去</summary>
    string SpeakerDeleteDump() => string.Join("\n--\n", new[] { "segments", "speakers", "corrections", "clean_lines", "voiceprints", "people" }
        .Select(t => string.Join("\n", db.Read(d => d.Query($"SELECT * FROM {t} ORDER BY {(t == "speakers" ? "meeting_id, idx" : "rowid")}"))
            .Select(r => string.Join(",", r.Columns.Select(c => c.Value switch
            {
                byte[] b => Convert.ToBase64String(b),
                _ => Convert.ToString(c.Value, System.Globalization.CultureInfo.InvariantCulture),
            })))))
        .Append(string.Join("\n", db.Read(d => d.Query("SELECT rowid, meeting_id, kind, ref, text FROM search ORDER BY rowid")).Select(r => string.Join(",", r.Columns.Select(c => c.Value))))));

    /// <summary>刪掉電視的 3 句：剩下的 seq 連續、搜尋找不到、校正建議和精簡版沒了、說話者和這場的聲紋、人物沒了；復原後每一列跟刪之前一樣</summary>
    [Fact]
    public void DeleteSpeakerSegmentsAndUndo()
    {
        var controller = Controller();
        var id = SeedSpeakerDeleteMeeting();
        var detail = MeetingDetail.Load(db, id)!;
        Assert.Equal(3, detail.LineCount(2));
        Assert.True(detail.CanDeleteLines(2));
        Assert.False(detail.CanDeleteLines(null));
        Assert.False(detail.CanDeleteLines(9));
        var before = SpeakerDeleteDump();

        controller.DeleteSpeakerSegments(id, 2);
        Assert.Empty(errors);
        Assert.Equal("已刪除「電視」的 3 句。會議紀錄沒有改，要的話按「重新整理」。", notices[^1]);
        Assert.Equal(["大家好", "我們開始", "好的", "（雜音）", "散會"], db.Segments(id).Select(s => s.Text));
        Assert.Equal([0, 1, 2, 3, 4], db.Segments(id).Select(s => s.Seq));
        Assert.Equal([1, 3], db.Speakers(id).Select(s => s.Idx));
        Assert.Equal(["開始"], db.Corrections(id).Select(c => c.Original));
        Assert.Equal(["大家好"], db.CleanLines(id).Values);
        Assert.DoesNotContain(db.Search("廣告"), h => h.Kind == SearchKind.Segment);
        Assert.Equal(0L, db.Read(d => d.Scalar("SELECT count(*) FROM voiceprints WHERE meeting_id = ? AND speaker_idx = 2", id)));
        Assert.Equal(["小明"], db.Read(d => d.Query("SELECT name FROM people ORDER BY id")).Select(r => r.Str("name")));
        Assert.Equal("刪除「電視」的 3 句", db.SpeakerUndoLabel(id));
        // 剩兩位說話者：還能刪；刪到剩一位就不放（等於刪掉整份逐字稿）
        Assert.True(MeetingDetail.Load(db, id)!.CanDeleteLines(3));

        controller.UndoSpeakerEdit(id);
        Assert.Equal("已復原：刪除「電視」的 3 句", notices[^1]);
        Assert.Equal(before, SpeakerDeleteDump());
        Assert.Contains(db.Search("廣告"), h => h.Kind == SearchKind.Segment);

        // 沒有這位說話者的句子：什麼都不動；只有一位說話者：不放
        Assert.Equal(0, db.DeleteSpeakerSegments(id, 9, "刪除"));
        Assert.Equal(before, SpeakerDeleteDump());
        // 確認開著時這個編號換了人（被合併、重新編號）：不刪
        controller.DeleteSpeakerSegments(id, 2, expecting: "別人");
        Assert.Equal(before, SpeakerDeleteDump());
        var single = db.InsertMeeting(new Meeting { Title = "一位", SourceFilename = "b.wav" }, null).Id!.Value;
        db.SaveTranscript(single, [new Segment { MeetingId = single, Seq = 0, End = 3, Speaker = 1, Text = "甲" }], 3, 1);
        Assert.False(MeetingDetail.Load(db, single)!.CanDeleteLines(1));
        // 說話者表有兩位、只有一位說話（辨識出來沒說話的）：一樣不放
        var silent = db.InsertMeeting(new Meeting { Title = "一位說話", SourceFilename = "c.wav" }, null).Id!.Value;
        db.SaveTranscript(silent, [new Segment { MeetingId = silent, Seq = 0, End = 3, Speaker = 1, Text = "乙" }], 3, 2);
        Assert.Equal(2, MeetingDetail.Load(db, silent)!.Speakers.Count);
        Assert.False(MeetingDetail.Load(db, silent)!.CanDeleteLines(1));

        // 垃圾桶裡的不能刪（確認前就提示）
        db.SetTrashed(id, true);
        Assert.False(controller.CanDeleteSpeakerSegments(id));
        Assert.Equal("垃圾桶裡的會議要先還原才能操作", notices[^1]);
        controller.DeleteSpeakerSegments(id, 2);
        Assert.Equal(8, db.Segments(id).Count);
    }

    /// <summary>刪了之後別場取了同樣的名字（新的人物）：復原時連到那個人，聲紋也給他（同 Mac）</summary>
    [Fact]
    public void UndoSpeakerDeleteLinksToAPersonCreatedMeanwhile()
    {
        var id = SeedSpeakerDeleteMeeting();
        Assert.Equal(3, db.DeleteSpeakerSegments(id, 2, "刪除「電視」的 3 句"));
        var other = db.InsertMeeting(new Meeting { Title = "另一場", SourceFilename = "c.wav" }, null).Id!.Value;
        db.SaveTranscript(other, [new Segment { MeetingId = other, Seq = 0, End = 3, Speaker = 1, Text = "新聞" }], 3, 1,
            new Dictionary<int, SpeakerVoice> { [1] = new(OneHot(5), 20, "mix") });
        db.RenameSpeaker(other, 1, "電視");
        db.LearnVoiceprint(other, 1, "電視");
        var person = db.Speakers(other)[0].PersonId!.Value;
        Assert.True(db.UndoSpeakerEdit(id));
        Assert.Equal(8, db.Segments(id).Count);
        Assert.Equal(person, db.Speakers(id).Single(s => s.Idx == 2).PersonId);
        Assert.Equal([person], db.Read(d => d.Query("SELECT person_id FROM voiceprints WHERE meeting_id = ? AND speaker_idx = 2", id)).Select(r => r.Long("person_id")));
        Assert.Equal(["小明", "電視"], db.Read(d => d.Query("SELECT name FROM people ORDER BY id")).Select(r => r.Str("name")));
    }

    /// <summary>
    /// Mac 存的快照（同一個情境，Mac 的 SpeakerDeleteTests 產生；Swift 的 JSONEncoder：鍵的順序不固定、斜線跳脫、整數的秒數沒有小數點）：
    /// 內容跟 Windows 存的一樣，Windows 也復原得了（反過來 Mac 的測試拿 Windows 存的復原）
    /// </summary>
    [Fact]
    public void SpeakerDeleteSnapshotMatchesMac()
    {
        const string mac = """{"segments":[{"speaker":1,"manual":false,"id":1},{"speaker":2,"manual":false,"id":2},{"speaker":1,"manual":false,"id":3},{"speaker":2,"manual":false,"id":4},{"speaker":2,"manual":true,"id":5},{"speaker":3,"manual":false,"id":6},{"manual":false,"id":7},{"speaker":1,"manual":false,"id":8}],"speakers":[{"audioSource":"mix","embedding":"AACAPwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==","name":"小明","idx":1,"speechSeconds":20,"personId":1,"learnVoice":true,"nameSource":"manual"},{"audioSource":"mix","embedding":"AAAAAAAAgD8AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==","name":"電視","idx":2,"speechSeconds":20,"personId":2,"learnVoice":true,"nameSource":"manual"},{"audioSource":"mix","embedding":"AAAAAAAAAAAAAIA\/AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==","name":"說話者 3","idx":3,"speechSeconds":20,"learnVoice":true,"nameSource":"default"}],"deletedMany":{"voiceprints":[{"audioSource":"mix","embedding":"AAAAAAAAgD8AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==","id":2,"createdAt":"2026-12-22T00:00:00Z","speakerIdx":2,"personId":2,"meetingId":1}],"people":[{"createdAt":"2026-12-22T00:00:00Z","id":2,"name":"電視"}],"seqs":[{"seq":0,"id":1},{"seq":1,"id":2},{"seq":2,"id":3},{"seq":3,"id":4},{"seq":4,"id":5},{"seq":5,"id":6},{"seq":6,"id":7},{"seq":7,"id":8}],"lines":[{"corrections":[],"clean":"天氣晴","segment":{"lowConfidence":false,"id":2,"start":5,"end":10,"speaker":2,"seq":1,"text":"今天天氣晴","kind":"final","speakerManual":false,"meetingId":1}},{"corrections":[{"segmentId":4,"suggestion":"廣播","id":1,"reason":"同音","status":"pending","original":"廣告","createdAt":"2026-12-22T00:00:00Z","meetingId":1}],"segment":{"lowConfidence":true,"id":4,"start":15,"end":20,"speaker":2,"seq":3,"text":"插播一則廣告","kind":"final","speakerManual":false,"meetingId":1}},{"corrections":[],"segment":{"lowConfidence":false,"id":5,"start":20,"end":25,"speaker":2,"seq":4,"text":"廣告後回來","kind":"final","speakerManual":true,"channel":1,"meetingId":1}}]}}""";
        var id = SeedSpeakerDeleteMeeting(fixedTimes: true);
        Assert.Equal(1, id);
        var before = SpeakerDeleteDump();
        Assert.Equal(3, db.DeleteSpeakerSegments(id, 2, "刪除「電視」的 3 句"));
        var windows = (string)db.Read(d => d.Scalar("SELECT snapshot FROM speaker_undo WHERE meeting_id = ?", id))!;
        Golden.SameEmbeddedJson(mac, windows, "deletedMany");
        db.Write(d => d.Execute("UPDATE speaker_undo SET snapshot = ? WHERE meeting_id = ?", mac, id));
        Assert.True(db.UndoSpeakerEdit(id));
        Assert.Equal(before, SpeakerDeleteDump());
    }

    // MARK: 一次選好幾句（R182、M§151）、從那個字開始播（R183、M§152）

    /// <summary>刪掉選起來的幾句（跨兩位說話者），復原後每一列跟刪之前一樣；別場的 id 混進來不會刪到別場；什麼都沒刪到時原本的復原還在</summary>
    [Fact]
    public void DeleteSelectedSegmentsAndUndo()
    {
        var controller = Controller();
        var id = SeedSpeakerDeleteMeeting();
        var other = db.InsertMeeting(new Meeting { Title = "別場", SourceFilename = "b.wav" }, null).Id!.Value;
        db.SaveTranscript(other, [new Segment { MeetingId = other, Seq = 0, End = 3, Speaker = 1, Text = "別場的一句" }], 3, 1);
        var before = SpeakerDeleteDump();
        List<long> Ids() => [.. db.Segments(id).Select(s => s.Id!.Value)];
        var ids = Ids();
        Assert.Equal(3, db.DeleteSegments(id, [ids[0], ids[1], ids[5], db.Segments(other)[0].Id!.Value], "刪除 3 句"));
        Assert.Equal([0, 1, 2, 3, 4], db.Segments(id).Select(s => s.Seq));
        Assert.Equal(new[] { ids[2], ids[3], ids[4], ids[6], ids[7] }, Ids());
        Assert.Single(db.Segments(other));
        controller.UndoSpeakerEdit(id);
        Assert.Equal("已復原：刪除 3 句", notices[^1]);
        Assert.Equal(before, SpeakerDeleteDump());

        db.ReassignSegments(id, [ids[0]], 2, "改成電視");
        Assert.Equal(0, db.DeleteSegments(id, [99_999], "刪除"));
        Assert.Equal(0, db.DeleteSegments(id, [], "刪除"));
        Assert.Equal("改成電視", db.SpeakerUndoLabel(id));
    }

    /// <summary>有沒有做成要回傳：不能刪、不能改的時候（在垃圾桶裡）選取留著、說原因（R182.8）</summary>
    [Fact]
    public void SelectedSegmentsTellWhetherAnythingChanged()
    {
        var controller = Controller();
        var id = SeedSpeakerDeleteMeeting();
        var ids = db.Segments(id).Select(s => s.Id!.Value).ToList();
        Assert.True(controller.DeleteSegments(id, ids[..3]));
        Assert.Equal("已刪除 3 句。要復原的話，在逐字稿按右鍵選「復原」。", Assert.Single(notices));
        Assert.Equal("刪除 3 句", db.SpeakerUndoLabel(id));
        // 一句時跟「刪除這句」一樣
        Assert.True(controller.DeleteSegments(id, [ids[3]]));
        Assert.Equal("已刪除這句。要復原的話，在逐字稿按右鍵選「復原」。", notices[^1]);
        Assert.False(controller.DeleteSegments(id, [ids[3]]));
        Assert.False(controller.DeleteSegments(id, []));
        Assert.True(controller.ReassignSegments(id, ids[6..], 3));
        Assert.Equal([3, 3], db.Segments(id).Where(s => ids.IndexOf(s.Id!.Value) >= 6).Select(s => s.Speaker));
        db.SetTrashed(id, true);
        notices.Clear();
        Assert.False(controller.DeleteSegments(id, ids[4..]));
        Assert.False(controller.DeleteSegments(id, [ids[4]]));
        Assert.False(controller.ReassignSegments(id, ids[4..], 1));
        Assert.Equal(Enumerable.Repeat("垃圾桶裡的會議要先還原才能操作", 3), notices);
        Assert.Equal(4, db.Segments(id).Count);
        Assert.Empty(errors);
    }

    /// <summary>從錄音估那個字在第幾秒：停頓不算時間；雙聲道只看說話的那一邊（另一邊一直在講話）；讀不到錄音照字數分</summary>
    [Fact]
    public async Task WordStartReadsTheAudio()
    {
        // 左邊 0～1 秒說話、1～3 秒安靜、3～4 秒說話；右邊從頭到尾都有聲音
        var left = Enumerable.Range(0, 80000).Select(i => i is < 16000 or (>= 48000 and < 64000) ? 0.3f * MathF.Sin(i * 0.3f) : 0).ToArray();
        var right = Enumerable.Range(0, 80000).Select(i => 0.3f * MathF.Sin(i * 0.2f)).ToArray();
        using (var w = new WavWriter(Path.Combine(paths.Audio, "mono.wav"), 1)) w.Write([left], left.Length);
        using (var w = new WavWriter(Path.Combine(paths.Audio, "both.wav"), 2)) w.Write([left, right], left.Length);
        // 48 kHz 的單聲道（匯入的檔案）：同樣的時間
        using (var w = new WavWriter(Path.Combine(paths.Audio, "48.wav"), 1, 48000)) w.Write([Enumerable.Range(0, 240000).Select(i => left[i / 3]).ToArray()], 240000);
        var controller = Controller();
        // 七個字的第五個：說了七分之四。左邊只有兩段各 1 秒，落在第二段；右邊沒有停頓，是 2.86 秒。都提早 0.35 秒
        const string text = "一二三四五六七";
        Task<double> At(string file, string channels, int? channel, double start = 0) => controller.WordStart(
            new Meeting { Id = 1, SourceFilename = "x", AudioFile = file, Channels = channels },
            new Segment { MeetingId = 1, Start = start, End = 5, Text = text, Channel = channel }, text, 4);
        Assert.InRange(await At("mono.wav", "mic", null), 2.7, 2.9);
        Assert.InRange(await At("48.wav", "mic", null), 2.7, 2.9);
        Assert.InRange(await At("both.wav", "both", 0), 2.7, 2.9);
        Assert.InRange(await At("both.wav", "both", 1), 2.45, 2.56);
        // 從 2 秒開始的一句：聲音只有 3～4 秒那一段
        Assert.InRange(await At("mono.wav", "mic", null, start: 2), 3.12, 3.32);
        Assert.Equal(5 * 4 / 7.0 - Transcribe.WordTiming.Lead, await At("沒有.wav", "mic", null), 6);
    }

    // MARK: 多選、清空垃圾桶（R88、M§62）

    [Fact]
    public void MultipleMeetingsTrashRestorePurge()
    {
        var controller = Controller();
        var (jia, yi) = (db.CreateFolder("甲"), db.CreateFolder("乙"));
        var ids = Enumerable.Range(1, 4).Select(i => db.InsertMeeting(new Meeting { Title = $"m{i}", SourceFilename = $"m{i}.wav", FolderId = i == 4 ? jia : null }, "wav")).ToList();
        foreach (var m in ids) WriteStereo(paths.AudioPath(m), 0.1);
        var all = ids.Select(m => m.Id!.Value).ToList();

        // 移到資料夾：已經在那裡的跳過；都在了就說明
        controller.MoveToFolder([all[2], all[3]], jia);
        Assert.Equal("已移到「甲」", notices[^1]);
        controller.MoveToFolder([all[2], all[3]], jia);
        Assert.Equal("這些會議都已經在「甲」", notices[^1]);
        controller.MoveToFolder(all, yi);
        Assert.Equal("已把 4 場會議移到「乙」", notices[^1]);
        Assert.Equal(new CommonFolder(yi), AppController.CommonFolderOf(db.MeetingRows(), all));
        controller.MoveToFolder([all[0]], null);
        Assert.Null(AppController.CommonFolderOf(db.MeetingRows(), all));
        controller.MoveToFolder(all, null);
        Assert.Equal("已把 3 場會議移出資料夾", notices[^1]);
        Assert.Equal(new CommonFolder(null), AppController.CommonFolderOf(db.MeetingRows(), all));

        // 移到垃圾桶：正在錄音的那場跳過、說明原因
        var source = Path.Combine(home.Path, "src.wav");
        WriteStereo(source, 30);
        var recording = controller.StartSimulatedRecording(source, 1, false, null)!.Value;
        // 只選錄音中的那一場：原因是底部的提示，不是錯誤（R160.3）
        var errorCount = errors.Count;
        controller.MoveToTrash([recording]);
        Assert.Equal("這場會議還在錄音，請先停止錄音再移到垃圾桶", notices[^1]);
        Assert.Equal(errorCount, errors.Count);
        controller.MoveToTrash([all[0], all[1], all[2], recording]);
        Assert.Equal("還在錄音的那場會議沒有移到垃圾桶，請先停止錄音", errors[^1]);
        Assert.Equal("已把 3 場會議移到垃圾桶，30 天內都可以還原", notices[^1]);
        controller.Recorder.Stop();
        Assert.Equal(3, db.MeetingRows(trash: true).Count);

        // 還原兩場：回到列表、選那兩場
        var revealed = new List<IReadOnlyList<long>>();
        controller.RevealMany += revealed.Add;
        controller.Restore([all[0], all[1]]);
        Assert.Equal([all[0], all[1]], revealed.Single());
        Assert.Single(db.MeetingRows(trash: true));

        // 永久刪除兩場、清空垃圾桶：錄音檔一起刪，刪之前先發 ReleasingAudio
        var released = new List<long>();
        controller.ReleasingAudio += released.Add;
        controller.MoveToTrash([all[0], all[1], all[3]]);
        controller.DeletePermanently([all[0], all[1]]);
        Assert.Equal([all[0], all[1]], released);
        Assert.Null(db.Meeting(all[0]));
        Assert.False(File.Exists(paths.AudioPath(ids[0])));
        Assert.Equal(2, db.MeetingRows(trash: true).Count);
        controller.EmptyTrash();
        Assert.Empty(db.MeetingRows(trash: true));
        Assert.Equal([all[0], all[1], all[2], all[3]], released.Order());
        Assert.False(File.Exists(paths.AudioPath(ids[3])));
    }
}
