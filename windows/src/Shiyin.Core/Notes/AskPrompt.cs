using System.Text.Json;
using Shiyin.Model;
using Shiyin.Text;

namespace Shiyin.Notes;

/// <summary>對會議提問（M§21.8、R19.6、D32）：單場用會議紀錄和逐字稿回答；跨會議先抽關鍵詞，再用全文搜尋找到的片段回答</summary>
public static class AskPrompt
{
    public sealed record Citation(long? MeetingId, string Time, string Quote);

    /// <summary>重點（R139.1、M§111）：一句話，Sources 是依據的出處的序號（從 1 開始）</summary>
    public sealed record Point(string Text, List<int> Sources);

    /// <summary>Text 是結論（一兩句；舊的存檔是整段回答，可能有「- 」列點）；Points 是重點，舊的存檔沒有（null）。
    /// DateFrom、DateTo：跨會議時照問題裡的時間範圍找的那段期間（R139.3），YYYY-MM-DD。
    /// Suggestions：AI 自己的建議（R162.1），舊的存檔沒有（null）；Stopped：回答到一半按了停止（R161.3），只有 true 才寫進 JSON。
    /// Folder：跨會議、範圍是「目前的資料夾」時問的是哪個資料夾（重新回答用原本的，同 Mac）</summary>
    public sealed record Answer(string Text, bool Found, List<Citation> Citations, List<string>? Keywords = null, List<long>? MeetingIds = null,
                                List<Point>? Points = null, string? DateFrom = null, string? DateTo = null, List<string>? Suggestions = null,
                                bool Stopped = false, long? Folder = null)
    {
        /// <summary>存進資料庫的 JSON：跟 Mac 一樣排序鍵、斜線不跳脫；沒有值的欄位不寫</summary>
        public string JsonString()
        {
            var o = new JNode.Obj().Add("answer", Text).Add("found", JNode.Of(Found))
                .Add("citations", new JNode.Arr(Citations.Select(c =>
                {
                    var item = new JNode.Obj();
                    if (c.MeetingId is long id) item.Add("meetingId", new JNode.Int(id));
                    return (JNode)item.Add("time", c.Time).Add("quote", c.Quote);
                })));
            if (Points is not null)
                o.Add("points", new JNode.Arr(Points.Select(point => (JNode)new JNode.Obj().Add("text", point.Text)
                    .Add("sources", new JNode.Arr(point.Sources.Select(n => (JNode)new JNode.Int(n)))))));
            if (Keywords is not null) o.Add("keywords", JNode.Of(Keywords));
            if (MeetingIds is not null) o.Add("meetingIds", new JNode.Arr(MeetingIds.Select(i => (JNode)new JNode.Int(i))));
            if (DateFrom is not null) o.Add("dateFrom", DateFrom);
            if (DateTo is not null) o.Add("dateTo", DateTo);
            if (Suggestions is not null) o.Add("suggestions", JNode.Of(Suggestions));
            if (Stopped) o.Add("stopped", JNode.Of(true));
            if (Folder is long folder) o.Add("folder", new JNode.Int(folder));
            return SwiftJsonWriter.Write(o, sortKeys: true, escapeSlashes: false);
        }

        /// <summary>
        /// 解析整理工具回傳的 JSON；只有 answer 一定要有，沒有（或不是 JSON 物件）回傳 null（M§21.8，同 Mac）：
        /// found 沒有時看有沒有出處，citations 沒有是空的，不是物件的出處略過，time、quote 沒有或是 null 時當成空字串
        /// </summary>
        public static Answer? Decode(string json)
        {
            if (JsonRead.Parse(json) is not { ValueKind: JsonValueKind.Object } root) return null;
            if (root.Str("answer") is not { } text) return null;
            var citations = new List<Citation>();
            if (root.Get("citations") is { ValueKind: JsonValueKind.Array } list)
                foreach (var c in list.EnumerateArray())
                    if (c.ValueKind == JsonValueKind.Object) citations.Add(new Citation(c.Long("meetingId"), c.Str("time") ?? "", c.Str("quote") ?? ""));
            var found = root.Bool("found") ?? citations.Count > 0;
            List<long>? ids = null;
            if (root.Get("meetingIds") is { ValueKind: JsonValueKind.Array } idList)
                ids = idList.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt64()).ToList();
            // 重點：不是物件的略過，text 沒有是空字串（之後由 Validate 丟掉），sources 裡不是整數的略過（同 Mac）
            List<Point>? points = null;
            if (root.Get("points") is { ValueKind: JsonValueKind.Array } pointList)
                points = pointList.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => new Point(x.Str("text") ?? "",
                    x.Get("sources") is { ValueKind: JsonValueKind.Array } s
                        ? s.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out _)).Select(n => n.GetInt32()).ToList() : [])).ToList();
            // 建議：不是字串的略過（同 Mac 的 Lossy）
            List<string>? suggestions = null;
            if (root.Get("suggestions") is { ValueKind: JsonValueKind.Array } suggestionList)
                suggestions = suggestionList.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
            return new Answer(text, found, citations, root.Strings("keywords"), ids, points, root.Str("dateFrom"), root.Str("dateTo"),
                suggestions, root.Bool("stopped") == true, root.Long("folder"));
        }
    }

    /// <summary>跨會議時一場會議的資料：會議紀錄的摘要、決議，加上搜尋命中的段落（前後各一段）</summary>
    public sealed record MeetingBlock(long Id, string Title, string Date, List<string> Summary, List<string> Lines);

    const string PointItems = """{"type":"object","additionalProperties":false,"required":["text","sources"],"properties":{"text":{"type":"string"},"sources":{"type":"array","items":{"type":"integer"}}}}""";
    const string CitationItems = """{"type":"object","additionalProperties":false,"required":["time","quote"],"properties":{"time":{"type":"string"},"quote":{"type":"string"}}}""";
    const string CrossCitationItems = """{"type":"object","additionalProperties":false,"required":["meetingId","time","quote"],"properties":{"meetingId":{"type":"integer"},"time":{"type":"string"},"quote":{"type":"string"}}}""";

    /// <summary>suggestions：AI 自己的建議（R162.1、M§136.6），放在 points 後面</summary>
    public const string MeetingSchema = """{"type":"object","additionalProperties":false,"required":["answer","points","suggestions","found","citations"],"properties":{"answer":{"type":"string"},"points":{"type":"array","items":""" + PointItems + """},"suggestions":{"type":"array","items":{"type":"string"}},"found":{"type":"boolean"},"citations":{"type":"array","items":""" + CitationItems + "}}}";
    public const string AllSchema = """{"type":"object","additionalProperties":false,"required":["answer","points","suggestions","found","citations"],"properties":{"answer":{"type":"string"},"points":{"type":"array","items":""" + PointItems + """},"suggestions":{"type":"array","items":{"type":"string"}},"found":{"type":"boolean"},"citations":{"type":"array","items":""" + CrossCitationItems + "}}}";
    public const string KeywordsSchema = """{"type":"object","additionalProperties":false,"required":["keywords","dateFrom","dateTo"],"properties":{"keywords":{"type":"array","items":{"type":"string"}},"dateFrom":{"type":"string"},"dateTo":{"type":"string"}}}""";

    /// <summary>工具說明是給模型看的，不是介面文字</summary>
    public static readonly OutputFormat MeetingFormat = new(MeetingSchema, "save_answer", "Save the answer to the question");
    public static readonly OutputFormat AllFormat = new(AllSchema, "save_answer", "Save the answer to the question");
    public static readonly OutputFormat KeywordsFormat = new(KeywordsSchema, "save_search_keywords", "Save the search keywords for the question");

    /// <summary>documents：有參考文件時加一條（M§39.3、R61.6）</summary>
    public static string MeetingSystem(MeetingLanguage l, bool documents = false)
    {
        var text = MeetingSystemBase(l);
        // 參考文件那一條的編號接在提問規則後面（M§111）
        return documents ? text + "\n" + DocumentPrompt.AskRule(l, NextRuleNumber(text)) : text;
    }

    /// <summary>規則的下一個編號：找「N.」開頭的行裡最大的 N（同 Mac 的 ScreenPrompt.nextRuleNumber）</summary>
    public static int NextRuleNumber(string text)
    {
        var last = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimStart(' ');
            var digits = new string(line.TakeWhile(char.IsAsciiDigit).ToArray());
            if (digits.Length > 0 && line.Length > digits.Length && line[digits.Length] == '.' && int.TryParse(digits, out var n)) last = Math.Max(last, n);
        }
        return last + 1;
    }

    static string MeetingSystemBase(MeetingLanguage l) => MeetingSystemRules(l) + "\n" + AdviceRules(l, 7);

    static string MeetingSystemRules(MeetingLanguage l) => l.Prompt("""
        你是會議助理，只根據提供的這場會議的內容（會議紀錄和逐字稿）回答使用者的問題。

        規則：
        1. 只用提供的內容回答，不要推測，也不要補充外部知識。內容裡沒有提到，就說這場會議沒有提到，found 填 false。
        2. answer 是結論：用一兩句話直接回答問題，不要列點。
        3. points 是支持結論的重點：每點一句（40 字以內），最多 6 點；sources 填這一點依據的 citations 序號（第一個是 1）。答案很簡單、一句就說完時，points 可以是空的。
        4. 每個重點都要有依據，放在 citations：time 照逐字稿的 [mm:ss] 或 [h:mm:ss] 寫，quote 是那一段的原文（節錄，60 字以內）。
        5. 問題提到時間（上週、昨天、這個月…）時，照提供的今天日期算，回答裡寫出實際的日期。
        6. 用提問的語言回答。
        """, """
        You are a meeting assistant. Answer the user's question using only the content provided from this meeting (the meeting notes and transcript).

        Rules:
        1. Use only the provided content. Do not guess or add outside knowledge. If the content does not mention it, say the meeting did not cover it and set "found" to false.
        2. "answer" is the conclusion: answer the question directly in one or two sentences, without a list.
        3. "points" are the key points behind the conclusion: one sentence each (at most 25 words), at most 6 points; "sources" lists the numbers of the citations each point is based on (the first citation is 1). If the answer is simple and fits in one sentence, "points" can be empty.
        4. Back every point with a citation: "time" as written in the transcript ([mm:ss] or [h:mm:ss]), "quote" the original words of that segment (an excerpt, at most 30 words).
        5. If the question mentions a time (last week, yesterday, this month…), work it out from the date given as today and state the actual dates in the answer.
        6. Answer in the language of the question.
        """, """
        あなたは会議アシスタントです。提供されたこの会議の内容（議事録と文字起こし）だけに基づいて、ユーザーの質問に答えてください。

        ルール：
        1. 提供された内容だけで答える。推測や外部の知識の補足はしない。内容に出てこない場合は、この会議では触れられていないと答え、found を false にする。
        2. answer は結論：質問に一、二文で直接答える。箇条書きにしない。
        3. points は結論を支える要点：一点一文（40 字以内）、最大 6 点。sources にはその要点の根拠になる citations の番号を入れる（最初が 1）。答えが簡単で一文で済む場合、points は空でもよい。
        4. 要点ごとに根拠を citations に入れる：time は文字起こしの [mm:ss] または [h:mm:ss] のとおり、quote はその段落の原文（抜粋、60 字以内）。
        5. 質問に時期（先週、昨日、今月…）が出てきたら、与えられた今日の日付をもとに考え、回答に実際の日付を書く。
        6. 質問と同じ言語で答える。
        """);

    public static string AllSystem(MeetingLanguage l) => AllSystemRules(l) + "\n" + AdviceRules(l, 8);

    static string AllSystemRules(MeetingLanguage l) => l.Prompt("""
        你是會議助理，只根據提供的幾場會議的片段回答使用者的問題。每場會議有編號、標題、日期、會議紀錄的摘要，以及跟問題有關的逐字稿片段。

        規則：
        1. 只用提供的內容回答，不要推測，也不要補充外部知識。都沒有提到，就說找不到相關的內容，found 填 false。
        2. answer 是結論：用一兩句話直接回答問題，不要列點。
        3. points 是支持結論的重點：每點一句（40 字以內），最多 6 點，不同會議的內容要說清楚是哪一場；sources 填這一點依據的 citations 序號（第一個是 1）。答案很簡單、一句就說完時，points 可以是空的。
        4. 每個重點都要有依據，放在 citations：meetingId 是那場會議的編號，time 照逐字稿片段的 [mm:ss] 或 [h:mm:ss] 寫，quote 是原文（節錄，60 字以內）。
        5. 會議的編號只放在 citations；answer 和 points 提到會議時寫標題或日期，不要寫編號。
        6. 問題提到時間範圍（上週、昨天、這個月…）時，照提供的今天日期算，回答裡寫出實際的日期範圍；那段期間沒有會議就直接說。
        7. 用提問的語言回答。
        """, """
        You are a meeting assistant. Answer the user's question using only the excerpts provided from several meetings. Each meeting has an ID, title, date, a summary from its notes, and transcript excerpts related to the question.

        Rules:
        1. Use only the provided content. Do not guess or add outside knowledge. If none of it is relevant, say nothing related was found and set "found" to false.
        2. "answer" is the conclusion: answer the question directly in one or two sentences, without a list.
        3. "points" are the key points behind the conclusion: one sentence each (at most 25 words), at most 6 points, making clear which meeting each comes from; "sources" lists the numbers of the citations each point is based on (the first citation is 1). If the answer is simple and fits in one sentence, "points" can be empty.
        4. Back every point with a citation: "meetingId" is the meeting's ID, "time" as written in the excerpt ([mm:ss] or [h:mm:ss]), "quote" the original words (an excerpt, at most 30 words).
        5. Meeting IDs go only in the citations. In "answer" and "points", refer to a meeting by its title or date, never by its ID.
        6. If the question mentions a time range (last week, yesterday, this month…), work it out from the date given as today and state the actual dates in the answer. If there were no meetings in that period, say so.
        7. Answer in the language of the question.
        """, """
        あなたは会議アシスタントです。提供された複数の会議の抜粋だけに基づいて、ユーザーの質問に答えてください。各会議には番号、タイトル、日付、議事録の要約、質問に関係する文字起こしの抜粋があります。

        ルール：
        1. 提供された内容だけで答える。推測や外部の知識の補足はしない。関係する内容がなければ、見つからなかったと答え、found を false にする。
        2. answer は結論：質問に一、二文で直接答える。箇条書きにしない。
        3. points は結論を支える要点：一点一文（40 字以内）、最大 6 点。どの会議の内容かをはっきりさせる。sources にはその要点の根拠になる citations の番号を入れる（最初が 1）。答えが簡単で一文で済む場合、points は空でもよい。
        4. 要点ごとに根拠を citations に入れる：meetingId はその会議の番号、time は抜粋の [mm:ss] または [h:mm:ss] のとおり、quote は原文（抜粋、60 字以内）。
        5. 会議の番号は citations にだけ入れる。answer と points で会議に触れるときはタイトルか日付で書き、番号は書かない。
        6. 質問に期間（先週、昨日、今月…）が出てきたら、与えられた今日の日付をもとに考え、回答に実際の日付の範囲を書く。その期間に会議がなければ、そう答える。
        7. 質問と同じ言語で答える。
        """);

    /// <summary>單場、錄音中、問所有會議的規則最後接的三條（R162、M§136.6，同 Mac 的 adviceRules）：AI 自己的建議放在 suggestions、
    /// 分清楚決定和暫定、換個角度；編號接著原本的最後一條</summary>
    public static string AdviceRules(MeetingLanguage l, int n) => l.Prompt($"""
        {n}. 使用者請你出主意（想一句可以說的話、建議怎麼做、比較做法）時，你自己的想法放在 suggestions（最多 3 條，每條一兩句，可以直接拿來用）。這是唯一可以加上自己想法的地方：answer 和 points 仍然只寫會議裡的內容，不要把建議寫成會議裡說過或已經決定的事。其他問題 suggestions 是空的。
        {n + 1}. 說到決定、進度時，分清楚已經決定（或完成）的和還在討論、暫定的，不要把還沒定的寫成已經決定。
        {n + 2}. 追問要求換個角度、換個說法時，沿用上一題的格式，提出跟之前的回答不同的內容。
        """, $"""
        {n}. When the user asks for your ideas (something they could say, what to do, a comparison of options), put your own ideas in "suggestions" (at most 3, one or two sentences each, ready to use). This is the only place for your own ideas: "answer" and "points" still contain only what is in the meeting, and never present a suggestion as something said or decided in the meeting. For other questions, "suggestions" is empty.
        {n + 1}. When talking about decisions or progress, keep what has been decided (or done) apart from what is still under discussion or tentative. Never present something undecided as decided.
        {n + 2}. If a follow-up asks for a different angle or different wording, keep the format of the previous answer and give something different from the earlier answers.
        """, $"""
        {n}. ユーザーがあなたの考えを求めたとき（言えそうな一言、どうすべきかの提案、やり方の比較）は、自分の考えを suggestions に入れる（最大 3 つ、各一、二文、そのまま使える形で）。自分の考えを書けるのはここだけ：answer と points には引き続き会議の内容だけを書き、提案を会議で言われたことや決まったこととして書かない。それ以外の質問では suggestions は空にする。
        {n + 1}. 決定や進捗について答えるときは、決まった（完了した）ことと、まだ議論中・暫定のことを区別し、決まっていないことを決まったこととして書かない。
        {n + 2}. 追加の質問で別の角度や別の言い方を求められたら、前の回答の形式のまま、これまでの回答と違う内容を出す。
        """);

    public static string KeywordsSystem(MeetingLanguage l) => l.Prompt("""
        把使用者對會議的問題，轉成用來全文搜尋會議逐字稿的關鍵詞。

        規則：
        1. 3～8 個關鍵詞，最重要的放前面。
        2. 包含同義詞、常見的說法、中英文寫法、簡稱（例如「寄信」也列「郵件」「mail」「SendGrid」）。
        3. 每個關鍵詞是一個詞或短語，至少 2 個字，不要整句、不要「會議」「討論」這種每場都有的詞。
        4. 問題有時間範圍（上週、昨天、這個月、10 月…）時，照提供的今天日期填 dateFrom、dateTo（YYYY-MM-DD，含頭尾）；沒有就填空字串。「上週」這種時間的說法不要當成關鍵詞。
        """, """
        Turn the user's question about their meetings into keywords for a full-text search of meeting transcripts.

        Rules:
        1. 3 to 8 keywords, most important first.
        2. Include synonyms, common phrasings, spellings in other languages and abbreviations (for "email", also list "mail", "SendGrid").
        3. Each keyword is a word or short phrase of at least 2 characters. No full sentences, and no words every meeting has, like "meeting" or "discuss".
        4. If the question refers to a time range (last week, yesterday, this month, October…), fill "dateFrom" and "dateTo" (YYYY-MM-DD, inclusive) based on the date given as today; otherwise use empty strings. Do not use time words such as "last week" as keywords.
        """, """
        会議についてのユーザーの質問を、会議の文字起こしを全文検索するためのキーワードに変換してください。

        ルール：
        1. キーワードは 3～8 個、重要なものから並べる。
        2. 同義語、よく使う言い方、英語・日本語の表記、略称も入れる（「メール送信」なら「メール」「mail」「SendGrid」も）。
        3. 各キーワードは語か短いフレーズで 2 文字以上。文全体や、「会議」「議論」のようにどの会議にもある語は入れない。
        4. 質問に期間（先週、昨日、今月、10 月…）があるときは、与えられた今日の日付をもとに dateFrom、dateTo（YYYY-MM-DD、両端を含む）を入れる。ないときは空文字列。「先週」のような時間の言葉はキーワードにしない。
        """);

    /// <summary>提示詞最前面一行今天的日期（R139.3）：「今天：2026-11-29（星期日）」；today 是 YYYY-MM-DD</summary>
    public static string TodayLine(string today, MeetingLanguage l)
    {
        var weekday = DateText.Weekday(today, l);
        return l.Prompt($"今天：{today}（{weekday}）", $"Today: {today} ({weekday})", $"今日：{today}（{weekday}）");
    }

    /// <summary>今天（YYYY-MM-DD）；DEBUG 的 --set debugToday=2026-11-29 固定（驗證日期範圍，M§111）</summary>
    public static Func<string> Today = () => DateText.String(DateOnly.FromDateTime(DateTime.Now));

    public static string MeetingPrompt(Meeting meeting, MeetingNotes? notes, IReadOnlyList<string> lines,
                                       IReadOnlyList<(string Question, string Answer)> history, string question, string today,
                                       IReadOnlyList<DocumentText>? documents = null)
    {
        var l = meeting.MeetingLanguage;
        var colon = l.Prompt("：", ": ", "：");
        var output = new List<string>
        {
            TodayLine(today, l),
            "",
            l.Prompt("會議標題", "Meeting title", "会議タイトル") + colon + meeting.DisplayTitle,
            l.Prompt("會議日期", "Meeting date", "会議の日付") + colon + meeting.MeetingDate,
        };
        if (meeting.ParticipantList.Count > 0)
            output.Add(l.Prompt("參加者", "Participants", "参加者") + colon + string.Join(l.Prompt("、", ", ", "、"), meeting.ParticipantList));
        if (notes is not null)
        {
            output.Add("");
            output.Add(l.Prompt("會議紀錄（JSON）", "Meeting notes (JSON)", "議事録（JSON）") + colon);
            output.Add(notes.JsonString());
        }
        if (documents is { Count: > 0 })
        {
            output.Add("");
            output.Add(DocumentPrompt.Block(documents, l));
        }
        output.Add("");
        output.Add(l.Prompt("逐字稿（[時間] 說話者：內容）", "Transcript ([time] speaker: text)", "文字起こし（[時刻] 話者：内容）") + colon);
        output.AddRange(lines);
        if (history.Count > 0)
        {
            output.Add("");
            output.Add(l.Prompt("之前的問答（追問時參考）", "Earlier questions and answers (for follow-ups)", "これまでの質問と回答（追加の質問の参考）") + colon);
            foreach (var item in history)
            {
                output.Add("Q" + colon + item.Question);
                output.Add("A" + colon + item.Answer);
            }
        }
        output.Add("");
        output.Add(l.Prompt("問題", "Question", "質問") + colon + question);
        return string.Join("\n", output);
    }

    // MARK: 錄音中提問（M§129、R154）

    /// <summary>錄音中問的存在 questions 的 scope（M§129.2，同 Mac 的 QuestionRecord.liveScope）：單場是空字串、跨會議是範圍</summary>
    public const string LiveScope = "live";

    /// <summary>
    /// 錄音中提問的系統提示詞（M§129.2，同 Mac 的 liveSystem）：單場的版本，開頭和規則 1 改成「到目前為止」，加規則 7 說明即時逐字稿；
    /// 參考文件的規則照單場接在後面。Windows 不錄會議中的畫面（design-windows §11.42），沒有畫面那一條
    /// </summary>
    public static string LiveSystem(MeetingLanguage l, bool documents = false)
    {
        var text = LiveSystemBase(l);
        return documents ? text + "\n" + DocumentPrompt.AskRule(l, NextRuleNumber(text)) : text;
    }

    static string LiveSystemBase(MeetingLanguage l) => LiveSystemRules(l) + "\n" + AdviceRules(l, 8);

    static string LiveSystemRules(MeetingLanguage l) => l.Prompt("""
        你是會議助理，這場會議還在進行中。只根據提供的這場會議到目前為止的內容（即時逐字稿和使用者的筆記）回答使用者的問題。

        規則：
        1. 只用提供的內容回答，不要推測，也不要補充外部知識。內容裡沒有提到，就說到目前為止還沒提到，found 填 false。
        2. answer 是結論：用一兩句話直接回答問題，不要列點。
        3. points 是支持結論的重點：每點一句（40 字以內），最多 6 點；sources 填這一點依據的 citations 序號（第一個是 1）。答案很簡單、一句就說完時，points 可以是空的。
        4. 每個重點都要有依據，放在 citations：time 照逐字稿的 [mm:ss] 或 [h:mm:ss] 寫，quote 是那一段的原文（節錄，60 字以內）。
        5. 問題提到時間（上週、昨天、這個月…）時，照提供的今天日期算，回答裡寫出實際的日期。
        6. 用提問的語言回答。
        7. 逐字稿是會議進行中的即時辨識，可能有錯字、沒有分說話者，會議還沒結束：只根據目前為止的內容回答；問到誰說的，就說逐字稿沒有分說話者，不要猜。
        """, """
        You are a meeting assistant, and this meeting is still in progress. Answer the user's question using only the content provided from this meeting so far (the live transcript and the user's notes).

        Rules:
        1. Use only the provided content. Do not guess or add outside knowledge. If the content does not mention it, say it has not come up so far and set "found" to false.
        2. "answer" is the conclusion: answer the question directly in one or two sentences, without a list.
        3. "points" are the key points behind the conclusion: one sentence each (at most 25 words), at most 6 points; "sources" lists the numbers of the citations each point is based on (the first citation is 1). If the answer is simple and fits in one sentence, "points" can be empty.
        4. Back every point with a citation: "time" as written in the transcript ([mm:ss] or [h:mm:ss]), "quote" the original words of that segment (an excerpt, at most 30 words).
        5. If the question mentions a time (last week, yesterday, this month…), work it out from the date given as today and state the actual dates in the answer.
        6. Answer in the language of the question.
        7. The transcript is live speech recognition from a meeting that has not ended: it may contain recognition errors and does not identify speakers. Answer only from what has been said so far; if asked who said something, say the transcript does not identify speakers, and do not guess.
        """, """
        あなたは会議アシスタントです。この会議はまだ進行中です。提供されたこの会議のここまでの内容（リアルタイムの文字起こしとユーザーのメモ）だけに基づいて、ユーザーの質問に答えてください。

        ルール：
        1. 提供された内容だけで答える。推測や外部の知識の補足はしない。内容に出てこない場合は、ここまでではまだ触れられていないと答え、found を false にする。
        2. answer は結論：質問に一、二文で直接答える。箇条書きにしない。
        3. points は結論を支える要点：一点一文（40 字以内）、最大 6 点。sources にはその要点の根拠になる citations の番号を入れる（最初が 1）。答えが簡単で一文で済む場合、points は空でもよい。
        4. 要点ごとに根拠を citations に入れる：time は文字起こしの [mm:ss] または [h:mm:ss] のとおり、quote はその段落の原文（抜粋、60 字以内）。
        5. 質問に時期（先週、昨日、今月…）が出てきたら、与えられた今日の日付をもとに考え、回答に実際の日付を書く。
        6. 質問と同じ言語で答える。
        7. 文字起こしは会議中のリアルタイム認識で、誤字があることがあり、話者は区別されておらず、会議はまだ終わっていない。ここまでの内容だけに基づいて答える。誰が言ったかを聞かれたら、文字起こしでは話者が区別されていないと答え、推測しない。
        """);

    /// <summary>
    /// 即時逐字稿的句子（已經定稿的，同 Mac 的 liveLines）：「[時間] 內容」，沒有說話者；時間從錄音開始算。前後空白去掉、空的句子不送
    /// </summary>
    public static List<string> LiveLines(IEnumerable<(double Start, string Text)> lines) =>
        [.. lines.Select(l => (l.Start, Text: l.Text.Trim())).Where(l => l.Text.Length > 0).Select(l => $"[{TimeFormat.String(l.Start)}] {l.Text}")];

    /// <summary>
    /// 錄音中提問的內容（M§129.2，同 Mac 的 livePrompt）：今天、會議標題（有填才寫）、日期、會議語言、參加者、使用者筆記（存好的）、
    /// 重點標記、參考文件、到目前為止的即時逐字稿、之前的問答、問題。沒有會議紀錄（錄音中還沒有）
    /// </summary>
    public static string LivePrompt(Meeting meeting, IReadOnlyList<string> lines, IReadOnlyList<Bookmark> bookmarks,
                                    IReadOnlyList<(string Question, string Answer)> history, string question, string today,
                                    IReadOnlyList<DocumentText>? documents = null)
    {
        var l = meeting.MeetingLanguage;
        var colon = l.Prompt("：", ": ", "：");
        var separator = l.Prompt("、", ", ", "、");
        var output = new List<string> { TodayLine(today, l), "" };
        var title = meeting.Title.Trim();
        if (title.Length > 0) output.Add(l.Prompt("會議標題", "Meeting title", "会議タイトル") + colon + title);
        output.Add(l.Prompt("會議日期", "Meeting date", "会議の日付") + colon + meeting.MeetingDate);
        var profile = l.Profile;
        output.Add(l.Prompt("會議語言", "Meeting language", "会議の言語") + colon + l.Prompt(profile.UiName.Zh, profile.UiName.En, profile.Name));
        if (meeting.ParticipantList.Count > 0)
            output.Add(l.Prompt("參加者", "Participants", "参加者") + colon + string.Join(separator, meeting.ParticipantList));
        var notes = meeting.UserNotes.Trim();
        if (notes.Length > 0)
        {
            output.Add("");
            output.Add(l.Prompt("使用者筆記（[時間] 是做筆記時的錄音時間）", "User notes ([time] is the recording time when the note was taken)",
                "ユーザーのメモ（[時刻] はメモを取ったときの録音時刻）") + colon);
            output.Add(notes);
        }
        if (bookmarks.Count > 0)
        {
            output.Add("");
            output.Add(l.Prompt("重點標記", "Bookmarks", "ブックマーク") + colon
                + string.Join(separator, bookmarks.Select(b => TimeFormat.String(b.Time) + (b.Label.Length == 0 ? "" : $" {b.Label}"))));
        }
        if (documents is { Count: > 0 })
        {
            output.Add("");
            output.Add(DocumentPrompt.Block(documents, l));
        }
        output.Add("");
        output.Add(l.Prompt("即時逐字稿（[時間] 內容；會議進行中，還沒分說話者）", "Live transcript ([time] text; the meeting is in progress, no speaker labels)",
            "リアルタイムの文字起こし（[時刻] 内容。会議中で、話者は区別されていない）") + colon);
        output.AddRange(lines);
        if (history.Count > 0)
        {
            output.Add("");
            output.Add(l.Prompt("之前的問答（追問時參考）", "Earlier questions and answers (for follow-ups)", "これまでの質問と回答（追加の質問の参考）") + colon);
            foreach (var item in history)
            {
                output.Add("Q" + colon + item.Question);
                output.Add("A" + colon + item.Answer);
            }
        }
        output.Add("");
        output.Add(l.Prompt("問題", "Question", "質問") + colon + question);
        return string.Join("\n", output);
    }

    /// <summary>
    /// 錄音中回答的出處對到即時逐字稿的哪一句（R154.2，同 Mac 的 LiveAsk.line）：畫面上的時間（整數秒）剛好是它的那一句優先，
    /// 再來是時間落在 start～end 裡的（start 照畫面上的寫法取整數秒；有好幾句取最後一句），都沒有就最接近的（一樣近取前面的）；沒有句子是 -1
    /// </summary>
    public static int LiveLineIndex(IReadOnlyList<(double Start, double End)> lines, double seconds)
    {
        static double Sane(double s) => double.IsFinite(s) ? Math.Clamp(s, 0, 1e9) : 0;
        var second = (long)Math.Truncate(Sane(seconds));
        for (var i = 0; i < lines.Count; i++)
            if ((long)Math.Truncate(Sane(lines[i].Start)) == second) return i;
        for (var i = lines.Count - 1; i >= 0; i--)
            if (Math.Floor(lines[i].Start) <= seconds && seconds <= lines[i].End) return i;
        var best = -1;
        var bestDistance = double.MaxValue;
        for (var i = 0; i < lines.Count; i++)
        {
            var (start, end) = lines[i];
            var distance = seconds < start ? start - seconds : seconds > end ? seconds - end : 0;
            if (distance < bestDistance) (best, bestDistance) = (i, distance);
        }
        return best;
    }

    public static string AllPrompt(MeetingLanguage l, IReadOnlyList<MeetingBlock> blocks, string question, string today)
    {
        var colon = l.Prompt("：", ": ", "：");
        var output = new List<string> { TodayLine(today, l), "" };
        foreach (var block in blocks)
        {
            output.Add(l.Prompt($"【會議 {block.Id}】", $"[Meeting {block.Id}]", $"【会議 {block.Id}】") + $" {block.Title}（{block.Date}）");
            if (block.Summary.Count > 0)
            {
                output.Add(l.Prompt("摘要、決議與待辦", "Summary, decisions and action items", "要約・決定事項・ToDo") + colon);
                output.AddRange(block.Summary.Select(s => "- " + s));
            }
            if (block.Lines.Count > 0)
            {
                output.Add(l.Prompt("逐字稿片段", "Transcript excerpts", "文字起こしの抜粋") + colon);
                output.AddRange(block.Lines);
            }
            output.Add("");
        }
        output.Add(l.Prompt("問題", "Question", "質問") + colon + question);
        return string.Join("\n", output);
    }

    public static string KeywordsPrompt(MeetingLanguage l, string question, string today) =>
        TodayLine(today, l) + "\n" + l.Prompt("問題：", "Question: ", "質問：") + question;

    /// <summary>丟掉不能用的出處：時間格式不對、跨會議時不是提供的會議。documentCitations：這場會議有參考文件，
    /// time 是空的引用是文件的出處，留著（M§39.3）。同一段原文（同一場、同一個時間、同樣的字）只留第一個；
    /// 重點的 sources 跟著換成留下來的序號，指到被丟掉的出處的拿掉（R139.1，同 Mac）</summary>
    public static Answer Validate(Answer answer, IReadOnlySet<long>? meetingIds, bool documentCitations = false)
    {
        var kept = new List<Citation>();
        var renumber = new Dictionary<int, int>();   // 原本的序號 → 留下來的序號（都從 1 開始）
        for (var index = 0; index < answer.Citations.Count; index++)
        {
            var c = answer.Citations[index];
            var time = TimeFormat.Clean(c.Time);
            var quote = c.Quote.Trim();
            var fromDocument = documentCitations && meetingIds is null && time.Length == 0 && quote.Length > 0;
            if (!fromDocument && TimeFormat.Seconds(time) is null) continue;
            long? id = c.MeetingId;
            if (meetingIds is not null)
            {
                if (id is not long value || !meetingIds.Contains(value)) continue;
            }
            else id = null;
            var citation = new Citation(id, time, quote);
            var same = kept.IndexOf(citation);
            if (same >= 0) renumber[index + 1] = same + 1;
            else
            {
                kept.Add(citation);
                renumber[index + 1] = kept.Count;
            }
        }
        var points = answer.Points?.Select(p => (Text: p.Text.Trim(), p.Sources)).Where(p => p.Text.Length > 0).Select(p =>
        {
            var sources = new List<int>();
            foreach (var n in p.Sources) if (renumber.TryGetValue(n, out var m) && !sources.Contains(m)) sources.Add(m);
            return new Point(p.Text, sources);
        }).ToList();
        var suggestions = answer.Suggestions?.Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        return answer with { Text = answer.Text.Trim(), Citations = kept, Points = points, Suggestions = suggestions };
    }

    /// <summary>讀到一半的回答（M§136.3，同 Mac 的 partialAnswer）：結論、重點、建議用到目前的字；出處只用結束了的（時間可能只寫了一半）；
    /// found 還沒出現時當成 true；再過 Validate（重點指到還沒來的出處時先不列）。什麼都還沒有時是 null</summary>
    public static Answer? PartialAnswer(string json, IReadOnlySet<long>? meetingIds, bool documentCitations = false)
    {
        if (PartialJson.Parse(json) is not Dictionary<string, object?> obj) return null;
        var text = obj.GetValueOrDefault("answer") as string ?? "";
        var points = (obj.GetValueOrDefault("points") as List<object?> ?? []).OfType<Dictionary<string, object?>>()
            .Where(p => p.GetValueOrDefault("text") is string)
            .Select(p => new Point((string)p["text"]!, p.ContainsKey(PartialJson.PartialKey) ? []
                : (p.GetValueOrDefault("sources") as List<object?> ?? []).OfType<long>().Select(n => (int)n).ToList())).ToList();
        var suggestions = (obj.GetValueOrDefault("suggestions") as List<object?> ?? []).OfType<string>().ToList();
        var citations = (obj.GetValueOrDefault("citations") as List<object?> ?? []).OfType<Dictionary<string, object?>>()
            .Where(c => !c.ContainsKey(PartialJson.PartialKey))
            .Select(c => new Citation(c.GetValueOrDefault("meetingId") as long?, c.GetValueOrDefault("time") as string ?? "", c.GetValueOrDefault("quote") as string ?? ""))
            .ToList();
        if (text.Length == 0 && points.Count == 0 && suggestions.Count == 0) return null;
        var found = obj.GetValueOrDefault("found") as bool? ?? true;
        return Validate(new Answer(text, found, citations, Points: points, Suggestions: suggestions), meetingIds, documentCitations);
    }

    /// <summary>跨會議的會議資料裡的一條待辦（R139.3：「上週要做什麼」要看得到待辦，同 Mac）</summary>
    public static string ActionLine(MeetingNotes.ActionItem item, MeetingLanguage l)
    {
        var owner = item.Owner.Trim();
        var colon = l.Prompt("：", ": ", "：");
        var task = string.Join(" ", item.Task.Split('\n', '\r').Select(x => x.Trim()).Where(x => x.Length > 0));
        var text = l.Prompt("待辦", "Action item", "ToDo") + colon + (owner.Length == 0 ? "" : owner + colon) + task;
        if (item.Due.Length > 0) text += l.Prompt($"（期限 {item.Due}）", $" (due {item.Due})", $"（期限 {item.Due}）");
        return item.Time.Length == 0 ? text : $"[{item.Time}] {text}";
    }

    /// <summary>抽出來的日期範圍：兩個都是 YYYY-MM-DD 才算；顛倒了就對調（同 Mac）</summary>
    public static (string From, string To)? DateRange(string? from, string? to)
    {
        // 重新寫成 YYYY-MM-DD（模型可能回沒補零的「2026-2-3」，照字串比會對不上會議日期；同 Mac）
        if (from?.Trim() is not { } f || to?.Trim() is not { } t || DateText.Date(f) is not { } fromDate || DateText.Date(t) is not { } toDate) return null;
        var (a, b) = (DateText.String(fromDate), DateText.String(toDate));
        return string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);
    }

    /// <summary>追問時帶進提示詞的上一個回答：結論接重點（「- 」開頭）</summary>
    public static string HistoryText(Answer answer, MeetingLanguage l)
    {
        // AI 的建議也帶（R162.3：換個角度時看得到上一次的建議）
        var label = l.Prompt("建議：", "Suggestion: ", "提案：");
        return string.Join("\n", new[] { answer.Text }.Concat((answer.Points ?? []).Select(p => "- " + p.Text)).Concat((answer.Suggestions ?? []).Select(s => label + s)));
    }
}
