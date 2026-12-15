import Foundation

/// 對會議提問（design §21.8、R19.6、D32）：單場用會議紀錄和逐字稿回答；跨會議先抽搜尋關鍵詞，再用全文搜尋找到的片段回答
enum AskPrompt {
    struct Citation: Codable, Hashable {
        /// 跨會議時是哪一場會議；單場時沒有
        var meetingId: Int64?
        var time: String
        var quote: String

        init(meetingId: Int64? = nil, time: String, quote: String) {
            self.meetingId = meetingId
            self.time = time
            self.quote = quote
        }

        /// 模型不一定照 schema 填（design §21.8）：time、quote 沒有或是 null 時當成空字串，之後由 validate 丟掉用不到的
        init(from decoder: Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            meetingId = try? c.decodeIfPresent(Int64.self, forKey: .meetingId)
            time = (try? c.decodeIfPresent(String.self, forKey: .time)) ?? ""
            quote = (try? c.decodeIfPresent(String.self, forKey: .quote)) ?? ""
        }

        private enum CodingKeys: String, CodingKey { case meetingId, time, quote }
    }

    /// 重點（R139.1、design §111）：一句話，sources 是依據的 citations 的序號（從 1 開始）
    struct Point: Codable, Hashable {
        var text: String
        var sources: [Int]

        init(text: String, sources: [Int]) {
            self.text = text
            self.sources = sources
        }

        /// 模型不一定照 schema 填：text 沒有是空字串（之後由 validate 丟掉），sources 裡不是整數的略過
        init(from decoder: Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            text = (try? c.decodeIfPresent(String.self, forKey: .text)) ?? ""
            sources = ((try? c.decodeIfPresent([Lossy<Int>].self, forKey: .sources)) ?? nil)?.compactMap(\.value) ?? []
        }

        private enum CodingKeys: String, CodingKey { case text, sources }
    }

    struct Answer: Codable, Hashable {
        /// 結論：一兩句直接回答（舊的存檔是整段回答，可能有「- 」列點）
        var answer: String
        /// 重點（R139.1）；舊的存檔沒有，是 nil
        var points: [Point]?
        /// AI 自己的建議（R162.1）：會議裡沒說過的想法；舊的存檔沒有，是 nil
        var suggestions: [String]?
        /// 提供的內容裡有沒有提到
        var found: Bool
        var citations: [Citation]
        /// 跨會議：用了哪些關鍵詞、送了哪些會議（存起來給畫面顯示「參考了 N 場會議」）
        var keywords: [String]?
        var meetingIds: [Int64]?
        /// 跨會議：照問題裡的時間範圍找的那段期間（R139.3），YYYY-MM-DD
        var dateFrom: String?
        var dateTo: String?
        /// 回答到一半按了「停止」（R161.3）：只有停止的才是 true
        var stopped: Bool?
        /// 跨會議、範圍是「目前的資料夾」時問的是哪個資料夾（重新回答用原本的，不用現在選的；2026-12-15 code review）
        var folder: Int64?

        init(answer: String, points: [Point]? = nil, suggestions: [String]? = nil, found: Bool, citations: [Citation], keywords: [String]? = nil,
             meetingIds: [Int64]? = nil, dateFrom: String? = nil, dateTo: String? = nil) {
            self.answer = answer
            self.points = points
            self.suggestions = suggestions
            self.found = found
            self.citations = citations
            self.keywords = keywords
            self.meetingIds = meetingIds
            self.dateFrom = dateFrom
            self.dateTo = dateTo
        }

        /// 只有 answer 一定要有（design §21.8）：found 沒有時看有沒有出處，citations 沒有是空的，不是物件的出處略過
        init(from decoder: Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            answer = try c.decode(String.self, forKey: .answer)
            points = ((try? c.decodeIfPresent([Lossy<Point>].self, forKey: .points)) ?? nil)?.compactMap(\.value)
            suggestions = ((try? c.decodeIfPresent([Lossy<String>].self, forKey: .suggestions)) ?? nil)?.compactMap(\.value)
            citations = ((try? c.decodeIfPresent([Lossy<Citation>].self, forKey: .citations)) ?? nil)?.compactMap(\.value) ?? []
            found = (try? c.decodeIfPresent(Bool.self, forKey: .found)) ?? !citations.isEmpty
            keywords = try? c.decodeIfPresent([String].self, forKey: .keywords)
            meetingIds = try? c.decodeIfPresent([Int64].self, forKey: .meetingIds)
            dateFrom = try? c.decodeIfPresent(String.self, forKey: .dateFrom)
            dateTo = try? c.decodeIfPresent(String.self, forKey: .dateTo)
            stopped = (try? c.decodeIfPresent(Bool.self, forKey: .stopped)) == true ? true : nil
            folder = try? c.decodeIfPresent(Int64.self, forKey: .folder)
        }

        private enum CodingKeys: String, CodingKey { case answer, points, suggestions, found, citations, keywords, meetingIds, dateFrom, dateTo, stopped, folder }
    }

    /// 陣列裡解不了的項目變成 nil，不讓整個陣列失敗
    private struct Lossy<T: Decodable>: Decodable {
        let value: T?
        init(from decoder: Decoder) throws { value = try? T(from: decoder) }
    }

    /// 跨會議時一場會議的資料：會議紀錄的摘要、決議，加上搜尋命中的段落（前後各一段）
    struct MeetingBlock {
        var id: Int64
        var title: String
        var date: String
        var summary: [String]
        var lines: [String]      // [時間] 說話者：內容
    }

    // MARK: 輸出格式

    private static let pointItems = #"{"type":"object","additionalProperties":false,"required":["text","sources"],"properties":{"text":{"type":"string"},"sources":{"type":"array","items":{"type":"integer"}}}}"#
    private static let citationItems = #"{"type":"object","additionalProperties":false,"required":["time","quote"],"properties":{"time":{"type":"string"},"quote":{"type":"string"}}}"#
    private static let crossCitationItems = #"{"type":"object","additionalProperties":false,"required":["meetingId","time","quote"],"properties":{"meetingId":{"type":"integer"},"time":{"type":"string"},"quote":{"type":"string"}}}"#

    /// suggestions：AI 自己的建議（R162.1、design §136.6），放在 points 後面
    static let meetingSchema = #"{"type":"object","additionalProperties":false,"required":["answer","points","suggestions","found","citations"],"properties":{"answer":{"type":"string"},"points":{"type":"array","items":"# + pointItems + #"},"suggestions":{"type":"array","items":{"type":"string"}},"found":{"type":"boolean"},"citations":{"type":"array","items":"# + citationItems + "}}}"
    static let allSchema = #"{"type":"object","additionalProperties":false,"required":["answer","points","suggestions","found","citations"],"properties":{"answer":{"type":"string"},"points":{"type":"array","items":"# + pointItems + #"},"suggestions":{"type":"array","items":{"type":"string"}},"found":{"type":"boolean"},"citations":{"type":"array","items":"# + crossCitationItems + "}}}"
    static let keywordsSchema = #"{"type":"object","additionalProperties":false,"required":["keywords","dateFrom","dateTo"],"properties":{"keywords":{"type":"array","items":{"type":"string"}},"dateFrom":{"type":"string"},"dateTo":{"type":"string"}}}"#

    /// 工具說明是給模型看的，不是介面文字
    static let meetingFormat = LLMClient.OutputFormat(schema: meetingSchema, toolName: "save_answer", toolDescription: "Save the answer to the question")
    static let allFormat = LLMClient.OutputFormat(schema: allSchema, toolName: "save_answer", toolDescription: "Save the answer to the question")
    static let keywordsFormat = LLMClient.OutputFormat(schema: keywordsSchema, toolName: "save_search_keywords",
                                                      toolDescription: "Save the search keywords for the question")

    // MARK: 提示詞（中文、英文、日文各一份）

    /// documents：有參考文件時加一條（design §39.3、R61.6）
    static func meetingSystem(_ l: MeetingLanguage, documents: Bool = false, screens: Bool = false) -> String {
        var text = meetingSystemBase(l)
        if documents { text += "\n" + DocumentPrompt.askRule(l, number: ScreenPrompt.nextRuleNumber(after: text)) }
        // 會議中的畫面（design §83.5、R109.7）：只帶文字，不送圖片
        if screens { text += "\n" + ScreenPrompt.askRule(l, number: ScreenPrompt.nextRuleNumber(after: text)) }
        return text
    }

    private static func meetingSystemBase(_ l: MeetingLanguage) -> String {
        meetingSystemRules(l) + "\n" + adviceRules(l, from: 7)
    }

    private static func meetingSystemRules(_ l: MeetingLanguage) -> String {
        l.prompt(zh: """
        你是會議助理，只根據提供的這場會議的內容（會議紀錄和逐字稿）回答使用者的問題。

        規則：
        1. 只用提供的內容回答，不要推測，也不要補充外部知識。內容裡沒有提到，就說這場會議沒有提到，found 填 false。
        2. answer 是結論：用一兩句話直接回答問題，不要列點。
        3. points 是支持結論的重點：每點一句（40 字以內），最多 6 點；sources 填這一點依據的 citations 序號（第一個是 1）。答案很簡單、一句就說完時，points 可以是空的。
        4. 每個重點都要有依據，放在 citations：time 照逐字稿的 [mm:ss] 或 [h:mm:ss] 寫，quote 是那一段的原文（節錄，60 字以內）。
        5. 問題提到時間（上週、昨天、這個月…）時，照提供的今天日期算，回答裡寫出實際的日期。
        6. 用提問的語言回答。
        """, en: """
        You are a meeting assistant. Answer the user's question using only the content provided from this meeting (the meeting notes and transcript).

        Rules:
        1. Use only the provided content. Do not guess or add outside knowledge. If the content does not mention it, say the meeting did not cover it and set "found" to false.
        2. "answer" is the conclusion: answer the question directly in one or two sentences, without a list.
        3. "points" are the key points behind the conclusion: one sentence each (at most 25 words), at most 6 points; "sources" lists the numbers of the citations each point is based on (the first citation is 1). If the answer is simple and fits in one sentence, "points" can be empty.
        4. Back every point with a citation: "time" as written in the transcript ([mm:ss] or [h:mm:ss]), "quote" the original words of that segment (an excerpt, at most 30 words).
        5. If the question mentions a time (last week, yesterday, this month…), work it out from the date given as today and state the actual dates in the answer.
        6. Answer in the language of the question.
        """, ja: """
        あなたは会議アシスタントです。提供されたこの会議の内容（議事録と文字起こし）だけに基づいて、ユーザーの質問に答えてください。

        ルール：
        1. 提供された内容だけで答える。推測や外部の知識の補足はしない。内容に出てこない場合は、この会議では触れられていないと答え、found を false にする。
        2. answer は結論：質問に一、二文で直接答える。箇条書きにしない。
        3. points は結論を支える要点：一点一文（40 字以内）、最大 6 点。sources にはその要点の根拠になる citations の番号を入れる（最初が 1）。答えが簡単で一文で済む場合、points は空でもよい。
        4. 要点ごとに根拠を citations に入れる：time は文字起こしの [mm:ss] または [h:mm:ss] のとおり、quote はその段落の原文（抜粋、60 字以内）。
        5. 質問に時期（先週、昨日、今月…）が出てきたら、与えられた今日の日付をもとに考え、回答に実際の日付を書く。
        6. 質問と同じ言語で答える。
        """)
    }

    static func allSystem(_ l: MeetingLanguage) -> String {
        allSystemRules(l) + "\n" + adviceRules(l, from: 8)
    }

    private static func allSystemRules(_ l: MeetingLanguage) -> String {
        l.prompt(zh: """
        你是會議助理，只根據提供的幾場會議的片段回答使用者的問題。每場會議有編號、標題、日期、會議紀錄的摘要，以及跟問題有關的逐字稿片段。

        規則：
        1. 只用提供的內容回答，不要推測，也不要補充外部知識。都沒有提到，就說找不到相關的內容，found 填 false。
        2. answer 是結論：用一兩句話直接回答問題，不要列點。
        3. points 是支持結論的重點：每點一句（40 字以內），最多 6 點，不同會議的內容要說清楚是哪一場；sources 填這一點依據的 citations 序號（第一個是 1）。答案很簡單、一句就說完時，points 可以是空的。
        4. 每個重點都要有依據，放在 citations：meetingId 是那場會議的編號，time 照逐字稿片段的 [mm:ss] 或 [h:mm:ss] 寫，quote 是原文（節錄，60 字以內）。
        5. 會議的編號只放在 citations；answer 和 points 提到會議時寫標題或日期，不要寫編號。
        6. 問題提到時間範圍（上週、昨天、這個月…）時，照提供的今天日期算，回答裡寫出實際的日期範圍；那段期間沒有會議就直接說。
        7. 用提問的語言回答。
        """, en: """
        You are a meeting assistant. Answer the user's question using only the excerpts provided from several meetings. Each meeting has an ID, title, date, a summary from its notes, and transcript excerpts related to the question.

        Rules:
        1. Use only the provided content. Do not guess or add outside knowledge. If none of it is relevant, say nothing related was found and set "found" to false.
        2. "answer" is the conclusion: answer the question directly in one or two sentences, without a list.
        3. "points" are the key points behind the conclusion: one sentence each (at most 25 words), at most 6 points, making clear which meeting each comes from; "sources" lists the numbers of the citations each point is based on (the first citation is 1). If the answer is simple and fits in one sentence, "points" can be empty.
        4. Back every point with a citation: "meetingId" is the meeting's ID, "time" as written in the excerpt ([mm:ss] or [h:mm:ss]), "quote" the original words (an excerpt, at most 30 words).
        5. Meeting IDs go only in the citations. In "answer" and "points", refer to a meeting by its title or date, never by its ID.
        6. If the question mentions a time range (last week, yesterday, this month…), work it out from the date given as today and state the actual dates in the answer. If there were no meetings in that period, say so.
        7. Answer in the language of the question.
        """, ja: """
        あなたは会議アシスタントです。提供された複数の会議の抜粋だけに基づいて、ユーザーの質問に答えてください。各会議には番号、タイトル、日付、議事録の要約、質問に関係する文字起こしの抜粋があります。

        ルール：
        1. 提供された内容だけで答える。推測や外部の知識の補足はしない。関係する内容がなければ、見つからなかったと答え、found を false にする。
        2. answer は結論：質問に一、二文で直接答える。箇条書きにしない。
        3. points は結論を支える要点：一点一文（40 字以内）、最大 6 点。どの会議の内容かをはっきりさせる。sources にはその要点の根拠になる citations の番号を入れる（最初が 1）。答えが簡単で一文で済む場合、points は空でもよい。
        4. 要点ごとに根拠を citations に入れる：meetingId はその会議の番号、time は抜粋の [mm:ss] または [h:mm:ss] のとおり、quote は原文（抜粋、60 字以内）。
        5. 会議の番号は citations にだけ入れる。answer と points で会議に触れるときはタイトルか日付で書き、番号は書かない。
        6. 質問に期間（先週、昨日、今月…）が出てきたら、与えられた今日の日付をもとに考え、回答に実際の日付の範囲を書く。その期間に会議がなければ、そう答える。
        7. 質問と同じ言語で答える。
        """)
    }

    /// 單場、錄音中、問所有會議的規則最後接的三條（R162、design §136.6）：AI 自己的建議放在 suggestions、分清楚決定和暫定、換個角度；
    /// 編號接著原本的最後一條
    static func adviceRules(_ l: MeetingLanguage, from n: Int) -> String {
        l.prompt(zh: """
        \(n). 使用者請你出主意（想一句可以說的話、建議怎麼做、比較做法）時，你自己的想法放在 suggestions（最多 3 條，每條一兩句，可以直接拿來用）。這是唯一可以加上自己想法的地方：answer 和 points 仍然只寫會議裡的內容，不要把建議寫成會議裡說過或已經決定的事。其他問題 suggestions 是空的。
        \(n + 1). 說到決定、進度時，分清楚已經決定（或完成）的和還在討論、暫定的，不要把還沒定的寫成已經決定。
        \(n + 2). 追問要求換個角度、換個說法時，沿用上一題的格式，提出跟之前的回答不同的內容。
        """, en: """
        \(n). When the user asks for your ideas (something they could say, what to do, a comparison of options), put your own ideas in "suggestions" (at most 3, one or two sentences each, ready to use). This is the only place for your own ideas: "answer" and "points" still contain only what is in the meeting, and never present a suggestion as something said or decided in the meeting. For other questions, "suggestions" is empty.
        \(n + 1). When talking about decisions or progress, keep what has been decided (or done) apart from what is still under discussion or tentative. Never present something undecided as decided.
        \(n + 2). If a follow-up asks for a different angle or different wording, keep the format of the previous answer and give something different from the earlier answers.
        """, ja: """
        \(n). ユーザーがあなたの考えを求めたとき（言えそうな一言、どうすべきかの提案、やり方の比較）は、自分の考えを suggestions に入れる（最大 3 つ、各一、二文、そのまま使える形で）。自分の考えを書けるのはここだけ：answer と points には引き続き会議の内容だけを書き、提案を会議で言われたことや決まったこととして書かない。それ以外の質問では suggestions は空にする。
        \(n + 1). 決定や進捗について答えるときは、決まった（完了した）ことと、まだ議論中・暫定のことを区別し、決まっていないことを決まったこととして書かない。
        \(n + 2). 追加の質問で別の角度や別の言い方を求められたら、前の回答の形式のまま、これまでの回答と違う内容を出す。
        """)
    }

    static func keywordsSystem(_ l: MeetingLanguage) -> String {
        l.prompt(zh: """
        把使用者對會議的問題，轉成用來全文搜尋會議逐字稿的關鍵詞。

        規則：
        1. 3～8 個關鍵詞，最重要的放前面。
        2. 包含同義詞、常見的說法、中英文寫法、簡稱（例如「寄信」也列「郵件」「mail」「SendGrid」）。
        3. 每個關鍵詞是一個詞或短語，至少 2 個字，不要整句、不要「會議」「討論」這種每場都有的詞。
        4. 問題有時間範圍（上週、昨天、這個月、10 月…）時，照提供的今天日期填 dateFrom、dateTo（YYYY-MM-DD，含頭尾）；沒有就填空字串。「上週」這種時間的說法不要當成關鍵詞。
        """, en: """
        Turn the user's question about their meetings into keywords for a full-text search of meeting transcripts.

        Rules:
        1. 3 to 8 keywords, most important first.
        2. Include synonyms, common phrasings, spellings in other languages and abbreviations (for "email", also list "mail", "SendGrid").
        3. Each keyword is a word or short phrase of at least 2 characters. No full sentences, and no words every meeting has, like "meeting" or "discuss".
        4. If the question refers to a time range (last week, yesterday, this month, October…), fill "dateFrom" and "dateTo" (YYYY-MM-DD, inclusive) based on the date given as today; otherwise use empty strings. Do not use time words such as "last week" as keywords.
        """, ja: """
        会議についてのユーザーの質問を、会議の文字起こしを全文検索するためのキーワードに変換してください。

        ルール：
        1. キーワードは 3～8 個、重要なものから並べる。
        2. 同義語、よく使う言い方、英語・日本語の表記、略称も入れる（「メール送信」なら「メール」「mail」「SendGrid」も）。
        3. 各キーワードは語か短いフレーズで 2 文字以上。文全体や、「会議」「議論」のようにどの会議にもある語は入れない。
        4. 質問に期間（先週、昨日、今月、10 月…）があるときは、与えられた今日の日付をもとに dateFrom、dateTo（YYYY-MM-DD、両端を含む）を入れる。ないときは空文字列。「先週」のような時間の言葉はキーワードにしない。
        """)
    }

    /// 提示詞最前面一行今天的日期（R139.3）：「今天：2026-11-29（星期日）」；today 是 YYYY-MM-DD
    static func todayLine(_ today: String, _ l: MeetingLanguage) -> String {
        let weekday = DateText.weekday(today, language: l)
        return l.prompt(zh: "今天：\(today)（\(weekday)）", en: "Today: \(today) (\(weekday))", ja: "今日：\(today)（\(weekday)）")
    }

    /// 今天（YYYY-MM-DD）；DEBUG 的 -debugToday 2026-11-29 固定（驗證日期範圍，design §111）
    static var today: String {
        #if DEBUG
        if let fixed = UserDefaults.standard.string(forKey: "debugToday"), DateText.date(fixed) != nil { return fixed }
        #endif
        return DateText.string(Date())
    }

    static func meetingPrompt(meeting: Meeting, notes: MeetingNotes?, lines: [String], history: [(question: String, answer: String)],
                              question: String, today: String, documents: [DocumentText] = [], screens: [ScreenText] = []) -> String {
        let l = meeting.meetingLanguage
        let colon = l.prompt(zh: "：", en: ": ", ja: "：")
        var out: [String] = [todayLine(today, l), ""]
        out.append(l.prompt(zh: "會議標題", en: "Meeting title", ja: "会議タイトル") + colon + meeting.displayTitle)
        out.append(l.prompt(zh: "會議日期", en: "Meeting date", ja: "会議の日付") + colon + meeting.meetingDate)
        if !meeting.participantList.isEmpty {
            out.append(l.prompt(zh: "參加者", en: "Participants", ja: "参加者") + colon + meeting.participantList.joined(separator: l.prompt(zh: "、", en: ", ", ja: "、")))
        }
        if let notes {
            out.append("")
            out.append(l.prompt(zh: "會議紀錄（JSON）", en: "Meeting notes (JSON)", ja: "議事録（JSON）") + colon)
            out.append(notes.jsonString())
        }
        if !screens.isEmpty {
            out.append("")
            out.append(ScreenPrompt.block(screens, language: l))
        }
        if !documents.isEmpty {
            out.append("")
            out.append(DocumentPrompt.block(documents, language: l))
        }
        out.append("")
        out.append(l.prompt(zh: "逐字稿（[時間] 說話者：內容）", en: "Transcript ([time] speaker: text)", ja: "文字起こし（[時刻] 話者：内容）") + colon)
        out += lines
        if !history.isEmpty {
            out.append("")
            out.append(l.prompt(zh: "之前的問答（追問時參考）", en: "Earlier questions and answers (for follow-ups)", ja: "これまでの質問と回答（追加の質問の参考）") + colon)
            for item in history {
                out.append("Q" + colon + item.question)
                out.append("A" + colon + item.answer)
            }
        }
        out.append("")
        out.append(l.prompt(zh: "問題", en: "Question", ja: "質問") + colon + question)
        return out.joined(separator: "\n")
    }

    static func allPrompt(_ l: MeetingLanguage, blocks: [MeetingBlock], question: String, today: String) -> String {
        let colon = l.prompt(zh: "：", en: ": ", ja: "：")
        var out: [String] = [todayLine(today, l), ""]
        for block in blocks {
            out.append(l.prompt(zh: "【會議 \(block.id)】", en: "[Meeting \(block.id)]", ja: "【会議 \(block.id)】") + " \(block.title)（\(block.date)）")
            if !block.summary.isEmpty {
                out.append(l.prompt(zh: "摘要、決議與待辦", en: "Summary, decisions and action items", ja: "要約・決定事項・ToDo") + colon)
                out += block.summary.map { "- " + $0 }
            }
            if !block.lines.isEmpty {
                out.append(l.prompt(zh: "逐字稿片段", en: "Transcript excerpts", ja: "文字起こしの抜粋") + colon)
                out += block.lines
            }
            out.append("")
        }
        out.append(l.prompt(zh: "問題", en: "Question", ja: "質問") + colon + question)
        return out.joined(separator: "\n")
    }

    static func keywordsPrompt(_ l: MeetingLanguage, question: String, today: String) -> String {
        todayLine(today, l) + "\n" + l.prompt(zh: "問題：", en: "Question: ", ja: "質問：") + question
    }

    // MARK: 錄音中提問（design §129、R154）

    /// 錄音中提問：單場的版本，開頭和規則 1 改成「到目前為止」，加一條說明即時逐字稿（規則 7）；參考文件、畫面的規則照單場接在後面
    static func liveSystem(_ l: MeetingLanguage, documents: Bool = false, screens: Bool = false) -> String {
        var text = liveSystemBase(l)
        if documents { text += "\n" + DocumentPrompt.askRule(l, number: ScreenPrompt.nextRuleNumber(after: text)) }
        if screens { text += "\n" + ScreenPrompt.askRule(l, number: ScreenPrompt.nextRuleNumber(after: text)) }
        return text
    }

    private static func liveSystemBase(_ l: MeetingLanguage) -> String {
        liveSystemRules(l) + "\n" + adviceRules(l, from: 8)
    }

    private static func liveSystemRules(_ l: MeetingLanguage) -> String {
        l.prompt(zh: """
        你是會議助理，這場會議還在進行中。只根據提供的這場會議到目前為止的內容（即時逐字稿和使用者的筆記）回答使用者的問題。

        規則：
        1. 只用提供的內容回答，不要推測，也不要補充外部知識。內容裡沒有提到，就說到目前為止還沒提到，found 填 false。
        2. answer 是結論：用一兩句話直接回答問題，不要列點。
        3. points 是支持結論的重點：每點一句（40 字以內），最多 6 點；sources 填這一點依據的 citations 序號（第一個是 1）。答案很簡單、一句就說完時，points 可以是空的。
        4. 每個重點都要有依據，放在 citations：time 照逐字稿的 [mm:ss] 或 [h:mm:ss] 寫，quote 是那一段的原文（節錄，60 字以內）。
        5. 問題提到時間（上週、昨天、這個月…）時，照提供的今天日期算，回答裡寫出實際的日期。
        6. 用提問的語言回答。
        7. 逐字稿是會議進行中的即時辨識，可能有錯字、沒有分說話者，會議還沒結束：只根據目前為止的內容回答；問到誰說的，就說逐字稿沒有分說話者，不要猜。
        """, en: """
        You are a meeting assistant, and this meeting is still in progress. Answer the user's question using only the content provided from this meeting so far (the live transcript and the user's notes).

        Rules:
        1. Use only the provided content. Do not guess or add outside knowledge. If the content does not mention it, say it has not come up so far and set "found" to false.
        2. "answer" is the conclusion: answer the question directly in one or two sentences, without a list.
        3. "points" are the key points behind the conclusion: one sentence each (at most 25 words), at most 6 points; "sources" lists the numbers of the citations each point is based on (the first citation is 1). If the answer is simple and fits in one sentence, "points" can be empty.
        4. Back every point with a citation: "time" as written in the transcript ([mm:ss] or [h:mm:ss]), "quote" the original words of that segment (an excerpt, at most 30 words).
        5. If the question mentions a time (last week, yesterday, this month…), work it out from the date given as today and state the actual dates in the answer.
        6. Answer in the language of the question.
        7. The transcript is live speech recognition from a meeting that has not ended: it may contain recognition errors and does not identify speakers. Answer only from what has been said so far; if asked who said something, say the transcript does not identify speakers, and do not guess.
        """, ja: """
        あなたは会議アシスタントです。この会議はまだ進行中です。提供されたこの会議のここまでの内容（リアルタイムの文字起こしとユーザーのメモ）だけに基づいて、ユーザーの質問に答えてください。

        ルール：
        1. 提供された内容だけで答える。推測や外部の知識の補足はしない。内容に出てこない場合は、ここまでではまだ触れられていないと答え、found を false にする。
        2. answer は結論：質問に一、二文で直接答える。箇条書きにしない。
        3. points は結論を支える要点：一点一文（40 字以内）、最大 6 点。sources にはその要点の根拠になる citations の番号を入れる（最初が 1）。答えが簡単で一文で済む場合、points は空でもよい。
        4. 要点ごとに根拠を citations に入れる：time は文字起こしの [mm:ss] または [h:mm:ss] のとおり、quote はその段落の原文（抜粋、60 字以内）。
        5. 質問に時期（先週、昨日、今月…）が出てきたら、与えられた今日の日付をもとに考え、回答に実際の日付を書く。
        6. 質問と同じ言語で答える。
        7. 文字起こしは会議中のリアルタイム認識で、誤字があることがあり、話者は区別されておらず、会議はまだ終わっていない。ここまでの内容だけに基づいて答える。誰が言ったかを聞かれたら、文字起こしでは話者が区別されていないと答え、推測しない。
        """)
    }

    /// 即時逐字稿的句子（已經定稿的）：「[時間] 內容」，沒有說話者；時間從錄音開始算。前後空白去掉、空的句子不送
    static func liveLines(_ lines: [(start: Double, text: String)]) -> [String] {
        lines.compactMap { line in
            let text = line.text.trimmingCharacters(in: .whitespacesAndNewlines)
            return text.isEmpty ? nil : "[\(TimeFormat.string(line.start))] \(text)"
        }
    }

    /// 錄音中提問的內容（design §129.2）：沒有會議紀錄；帶使用者的筆記、標記重點、到目前為止的即時逐字稿
    static func livePrompt(meeting: Meeting, lines: [String], bookmarks: [Bookmark], history: [(question: String, answer: String)],
                           question: String, today: String, documents: [DocumentText] = [], screens: [ScreenText] = []) -> String {
        let l = meeting.meetingLanguage
        let colon = l.prompt(zh: "：", en: ": ", ja: "：")
        let separator = l.prompt(zh: "、", en: ", ", ja: "、")
        var out: [String] = [todayLine(today, l), ""]
        let title = meeting.title.trimmingCharacters(in: .whitespacesAndNewlines)
        if !title.isEmpty { out.append(l.prompt(zh: "會議標題", en: "Meeting title", ja: "会議タイトル") + colon + title) }
        out.append(l.prompt(zh: "會議日期", en: "Meeting date", ja: "会議の日付") + colon + meeting.meetingDate)
        let profile = l.profile
        out.append(l.prompt(zh: "會議語言", en: "Meeting language", ja: "会議の言語") + colon
                   + l.prompt(zh: profile.uiName.zh, en: profile.uiName.en, ja: profile.name))
        if !meeting.participantList.isEmpty {
            out.append(l.prompt(zh: "參加者", en: "Participants", ja: "参加者") + colon + meeting.participantList.joined(separator: separator))
        }
        let notes = meeting.userNotes.trimmingCharacters(in: .whitespacesAndNewlines)
        if !notes.isEmpty {
            out.append("")
            out.append(l.prompt(zh: "使用者筆記（[時間] 是做筆記時的錄音時間）", en: "User notes ([time] is the recording time when the note was taken)",
                                ja: "ユーザーのメモ（[時刻] はメモを取ったときの録音時刻）") + colon)  // l10n-skip
            out.append(notes)
        }
        if !bookmarks.isEmpty {
            out.append("")
            out.append(l.prompt(zh: "重點標記", en: "Bookmarks", ja: "ブックマーク") + colon
                       + bookmarks.map { TimeFormat.string($0.time) + ($0.label.isEmpty ? "" : " \($0.label)") }.joined(separator: separator))
        }
        if !screens.isEmpty {
            out.append("")
            out.append(ScreenPrompt.block(screens, language: l))
        }
        if !documents.isEmpty {
            out.append("")
            out.append(DocumentPrompt.block(documents, language: l))
        }
        out.append("")
        out.append(l.prompt(zh: "即時逐字稿（[時間] 內容；會議進行中，還沒分說話者）", en: "Live transcript ([time] text; the meeting is in progress, no speaker labels)",
                            ja: "リアルタイムの文字起こし（[時刻] 内容。会議中で、話者は区別されていない）") + colon)  // l10n-skip
        out += lines
        if !history.isEmpty {
            out.append("")
            out.append(l.prompt(zh: "之前的問答（追問時參考）", en: "Earlier questions and answers (for follow-ups)", ja: "これまでの質問と回答（追加の質問の参考）") + colon)
            for item in history {
                out.append("Q" + colon + item.question)
                out.append("A" + colon + item.answer)
            }
        }
        out.append("")
        out.append(l.prompt(zh: "問題", en: "Question", ja: "質問") + colon + question)
        return out.joined(separator: "\n")
    }

    // MARK: 送出

    /// onPartial：回答邊產生邊顯示（design §136.1），收到到目前為止的 JSON 原文；nil 時照舊一次拿完整的
    @MainActor
    static func generate<T: Decodable>(_ type: T.Type, provider: LLMProvider, model: String, system: String, prompt: String,
                                       format: LLMClient.OutputFormat, onStart: (Subprocess) -> Void,
                                       onPartial: (@Sendable (String) -> Void)? = nil) async throws -> T {
        let data = if let onPartial {
            try await LLMClient.streamJSON(provider: provider, model: model, system: system, prompt: prompt, format: format,
                                           onStart: onStart, onPartial: onPartial)
        } else {
            try await LLMClient.generateJSON(provider: provider, model: model, system: system, prompt: prompt, format: format, onStart: onStart)
        }
        do { return try JSONDecoder().decode(T.self, from: data) }
        catch { throw LLMError.badAnswer(error.localizedDescription + provider.badOutputHint) }
    }

    /// 丟掉不能用的出處：時間格式不對、跨會議時不是提供的會議
    /// documentCitations：這場會議有參考文件，time 是空的引用是文件的出處，留著（design §39.3）
    /// 同一段原文（同一場、同一個時間、同樣的字）只留第一個；重點的 sources 跟著換成留下來的序號，指到被丟掉的出處的拿掉（R139.1）
    static func validate(_ answer: Answer, meetingIds: Set<Int64>?, documentCitations: Bool = false) -> Answer {
        var result = answer
        result.answer = answer.answer.trimmingCharacters(in: .whitespacesAndNewlines)
        var kept: [Citation] = []
        var renumber: [Int: Int] = [:]   // 原本的序號 → 留下來的序號（都從 1 開始）
        for (index, original) in answer.citations.enumerated() {
            var c = original
            c.time = TimeFormat.clean(c.time)
            c.quote = c.quote.trimmingCharacters(in: .whitespacesAndNewlines)
            let fromDocument = documentCitations && meetingIds == nil && c.time.isEmpty && !c.quote.isEmpty
            guard fromDocument || TimeFormat.seconds(c.time) != nil else { continue }
            if let meetingIds {
                guard let id = c.meetingId, meetingIds.contains(id) else { continue }
            } else {
                c.meetingId = nil
            }
            if let same = kept.firstIndex(of: c) {
                renumber[index + 1] = same + 1
            } else {
                kept.append(c)
                renumber[index + 1] = kept.count
            }
        }
        result.citations = kept
        result.points = answer.points?.compactMap { point in
            let text = point.text.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !text.isEmpty else { return nil }
            var sources: [Int] = []
            for n in point.sources { if let m = renumber[n], !sources.contains(m) { sources.append(m) } }
            return Point(text: text, sources: sources)
        }
        result.suggestions = answer.suggestions?.map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }.filter { !$0.isEmpty }
        return result
    }

    /// 讀到一半的回答（design §136.3）：結論、重點、建議用到目前的字；出處只用結束了的（時間可能只寫了一半）；
    /// found 還沒出現時當成 true；再過 validate（重點指到還沒來的出處時先不列）。什麼都還沒有時是 nil
    static func partialAnswer(_ json: String, meetingIds: Set<Int64>?, documentCitations: Bool = false) -> Answer? {
        guard let object = PartialJSON.parse(json) as? [String: Any] else { return nil }
        let answer = object["answer"] as? String ?? ""
        let points: [Point] = (object["points"] as? [Any] ?? []).compactMap { item in
            guard let point = item as? [String: Any], let text = point["text"] as? String else { return nil }
            let partial = point[PartialJSON.partialKey] as? Bool == true
            return Point(text: text, sources: partial ? [] : (point["sources"] as? [Any] ?? []).compactMap { $0 as? Int })
        }
        let suggestions = (object["suggestions"] as? [Any] ?? []).compactMap { $0 as? String }
        let citations: [Citation] = (object["citations"] as? [Any] ?? []).compactMap { item in
            guard let c = item as? [String: Any], c[PartialJSON.partialKey] as? Bool != true else { return nil }
            return Citation(meetingId: (c["meetingId"] as? Int).map(Int64.init), time: c["time"] as? String ?? "", quote: c["quote"] as? String ?? "")
        }
        guard !answer.isEmpty || !points.isEmpty || !suggestions.isEmpty else { return nil }
        let found = object["found"] as? Bool ?? true
        return validate(Answer(answer: answer, points: points, suggestions: suggestions, found: found, citations: citations),
                        meetingIds: meetingIds, documentCitations: documentCitations)
    }

    /// 跨會議的會議資料裡的一條待辦（R139.3：「上週要做什麼」要看得到待辦）
    static func actionLine(_ item: MeetingNotes.ActionItem, language l: MeetingLanguage) -> String {
        let owner = item.owner.trimmingCharacters(in: .whitespaces)
        let colon = l.prompt(zh: "：", en: ": ", ja: "：")
        let task = item.task.components(separatedBy: .newlines).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }.joined(separator: " ")
        var text = l.prompt(zh: "待辦", en: "Action item", ja: "ToDo") + colon + (owner.isEmpty ? "" : owner + colon) + task
        if !item.due.isEmpty { text += l.prompt(zh: "（期限 \(item.due)）", en: " (due \(item.due))", ja: "（期限 \(item.due)）") }
        return item.time.isEmpty ? text : "[\(item.time)] \(text)"
    }

    /// 抽出來的日期範圍：兩個都是日期才算，重新寫成 YYYY-MM-DD（模型可能回沒補零的「2026-2-3」，照字串比會對不上會議日期）；顛倒了就對調
    static func dateRange(from: String?, to: String?) -> ClosedRange<String>? {
        guard let fromDate = from.flatMap({ DateText.date($0.trimmingCharacters(in: .whitespaces)) }),
              let toDate = to.flatMap({ DateText.date($0.trimmingCharacters(in: .whitespaces)) }) else { return nil }
        let (a, b) = (DateText.string(fromDate), DateText.string(toDate))
        return min(a, b)...max(a, b)
    }

    /// 追問時帶進提示詞的上一個回答：結論接重點（「- 」開頭），再來 AI 的建議（「建議：」開頭，R162.3：換個角度時看得到上一次的建議）
    static func historyText(_ answer: Answer, language l: MeetingLanguage) -> String {
        let label = l.prompt(zh: "建議：", en: "Suggestion: ", ja: "提案：")
        return ([answer.answer] + (answer.points ?? []).map { "- " + $0.text } + (answer.suggestions ?? []).map { label + $0 })
            .joined(separator: "\n")
    }
}
