using Shiyin.Model;
using Shiyin.Text;

namespace Shiyin.Notes;

/// <summary>校稿時使用者的一題回答</summary>
public sealed record ReviewAnswer(string Time, string Question, string Answer);

/// <summary>
/// 整理需要的材料；Documents 是會議參考資料（M§39.3、R61.5），沒有文件時提示詞跟以前一字不差。
/// 定期會議的上一場（M§73）D177 拿掉
/// </summary>
public sealed record NotesContext(
    Meeting Meeting, IReadOnlyList<Segment> Segments, IReadOnlyDictionary<int, string> Speakers,
    IReadOnlyList<Bookmark> Bookmarks, IReadOnlyList<string> Glossary, TemplateDefinition Template,
    IReadOnlyList<DocumentText>? Documents = null)
{
    /// <summary>
    /// 整理的期間改了名的說話者（M§21.6，同 Mac 的 renamedSpeakers）：開始整理時的名字 → 現在的名字，沒改的也列（取代時要用）；都沒改是空的。
    /// 分法變了（重新辨識說話者、別台拆了句子）對不上誰是誰，不換；兩位同名、只改了一位時分不出是哪一位，那個名字不換。
    /// simplified：紀錄已經轉成簡體，開始時的名字也轉過再找（換上去的照現在的名字，跟平常改名一樣）
    /// </summary>
    public Dictionary<string, string> RenamedSpeakers(IReadOnlyDictionary<int, string> now, IReadOnlyList<Segment> current, bool simplified = false)
    {
        var renamed = SpokenNames(now)
            .Select(p => (p.Old, p.New, Written: simplified ? ChineseScript.ToSimplified(p.Old) : p.Old))
            .GroupBy(p => p.Written, p => p.New == p.Old ? p.Written : p.New)
            .ToDictionary(g => g.Key, g => g.Distinct().ToList());
        if (renamed.All(p => p.Value is [var only] && only == p.Key) || !Segments.Select(s => s.Speaker).SequenceEqual(current.Select(s => s.Speaker))) return [];
        return renamed.ToDictionary(p => p.Key, p => p.Value is [var only] ? only : p.Key);
    }

    /// <summary>開始時和現在的說話者名字，紀錄裡可能寫的都算（校稿比「這一題確認過沒」用，MeetingNotes.WithoutReviewItemsResolvedBetween）</summary>
    public HashSet<string> SpeakerNames(IReadOnlyDictionary<int, string> now) => SpokenNames(now).SelectMany(p => new[] { p.Old, p.New }).ToHashSet();

    /// <summary>說過話的每一位：開始整理時的名字、現在的名字（沒有名字的是預設名稱）</summary>
    IEnumerable<(string Old, string New)> SpokenNames(IReadOnlyDictionary<int, string> now) => Segments.Select(s => s.Speaker).OfType<int>().Distinct()
        .Select(idx => (Name(Speakers, idx), Name(now, idx)));

    string Name(IReadOnlyDictionary<int, string> names, int idx) => names.GetValueOrDefault(idx) ?? Meeting.MeetingLanguage.DefaultSpeaker(idx);
}

/// <summary>整理與校稿的提示詞（M§8.3），依會議語言分成中文、英文、日文三份。中文要跟 3.0 一字不差（R28.1）</summary>
public static class NotesPrompt
{
    /// <summary>
    /// documents：有參考文件時接上文件的規則（M§39.3、D133）。語言的兩級（M§41.2、D140、D141）：
    /// 共用別的語言那份的精調語言（粵語）最後接一段逐字稿的說明；一般語言（韓文）用英文那份、改成用那個語言寫
    /// </summary>
    public static string System(MeetingLanguage language, bool documents = false)
    {
        var text = language.Prompt(SystemChinese, SystemEnglish, SystemJapanese);
        var profile = language.Profile;
        if (profile.IsGeneral && profile.OutputName is { } name)
            text = text.Replace("written entirely in English.", $"written entirely in {name}.", StringComparison.Ordinal)
                .Replace("(translated into English if it is not in English)", $"(translated into {name} if it is not in {name})", StringComparison.Ordinal);
        if (documents) text += "\n" + DocumentPrompt.NotesRules(language);
        if (profile.TranscriptNote is { } note) text += "\n\n" + note.Notes;
        if (profile.IsGeneral && profile.OutputName is { } output)
            text += $"\n\nOutput language: {output}. Every text value in the JSON (title, summary, key points by person, decisions, action items, "
                + $"open questions, topics, custom sections, review questions) must be in {output}; keep the JSON keys and the time format as they are.";
        return text;
    }

    public const string SystemChinese = """
        你是會議紀錄整理者。根據使用者提供的會議逐字稿，整理成結構化的會議紀錄，一律使用繁體中文（台灣用語）。

        規則：
        1. 只根據逐字稿與使用者筆記撰寫，不要補充沒有提到的資訊。
        2. 逐字稿來自語音辨識，英文術語、人名、縮寫常被聽錯（同一個詞可能出現好幾種寫法）。請依上下文和詞彙表推斷正確寫法，但凡是推斷出來的專有名詞、人名，一定要列進 reviewItems 讓使用者確認。
        3. 每一條紀錄（summary、people 的 points、decisions、actionItems、openQuestions、topics 的 points、custom 的 items）都要填 time：該內容在逐字稿中出現的時間點，寫成 mm:ss（例如 03:15，超過一小時寫 1:03:15），不要加括號。綜合多處的內容，填最主要的那一處。
        4. 逐字稿每行標有說話者。actionItems 的 owner 只填明確提到的負責人，優先使用說話者的名字；不明確就留空字串並列進 reviewItems。
        5. actionItems 的 due 依提示中的「會議日期」換算成 yyyy-MM-dd（例如「下週三」要依會議日期和星期幾推算，星期幾要算對）；沒提到期限就留空字串，提到但不明確就留空並列進 reviewItems。
        6. reviewItems 最多 8 題，相近的問題要合併；只問會影響紀錄正確性的地方：專有名詞、人名、負責人、期限、方案內容。每題的 time 填相關段落的時間點。能用「是」或「不是」回答的題目（例如「負責人是小田切嗎？」）寫成是非題，yesNo 填 true；要使用者說出答案的（例如「這個系統的正確名稱是什麼？」）yesNo 填 false。
        7. 「使用者筆記」與「重點標記」代表使用者自己認為重要的內容，必須納入紀錄；筆記裡逐字稿沒有的資訊也可以寫入，但不要改變原意。
        8. 依「範本」只產生指定的段落，沒指定的段落給空陣列。custom 依範本的自訂段落順序產生，title 用範本給的段落名稱。
        9. topics 依議題分段，start 填該議題開始的時間點。
        10. title：提示中有「現有標題」就原樣回傳；沒有就依內容取一個 20 字以內的標題。
        11. 時間點格式一律是 mm:ss，超過一小時用 h:mm:ss，與逐字稿相同。沒有時間資訊時填空字串。
        12. 範本要產生 people 時，依說話者整理每個人在會議中的主要意見、提議、報告和答應要做的事，每人 1～4 條；name 用逐字稿裡的說話者名稱，同一個人只列一次；只有一位說話者或逐字稿沒有標說話者時給空陣列。
        """;

    public const string SystemEnglish = """
        You write meeting notes. Based on the meeting transcript the user provides, produce structured meeting notes, written entirely in English.

        Rules:
        1. Write only from the transcript and the user's notes. Do not add information that was not mentioned.
        2. The transcript comes from speech recognition, so technical terms, names and abbreviations are often misheard (the same word may appear spelled several ways). Infer the correct spelling from context and the glossary, but every proper noun or name you inferred must be listed in reviewItems for the user to confirm.
        3. Every item (summary, the points in people, decisions, actionItems, openQuestions, the points in topics, the items in custom) must have a time: when that content appears in the transcript, written as mm:ss (for example 03:15; over an hour, 1:03:15), without brackets. If it combines several places, use the main one.
        4. Each transcript line is labeled with a speaker. For actionItems, owner is only someone explicitly named as responsible, preferring the speaker's name; if it is unclear, leave an empty string and add it to reviewItems.
        5. For actionItems, convert due to yyyy-MM-dd based on the "Meeting date" in the prompt (for example, "next Wednesday" must be worked out from the meeting date and its weekday, and the weekday must be right). If no deadline is mentioned, leave an empty string; if one is mentioned but unclear, leave it empty and add it to reviewItems.
        6. At most 8 reviewItems; merge similar questions. Only ask about things that affect accuracy: proper nouns, names, owners, deadlines, details of a proposal. Each item's time is the related part of the transcript. If a question can be answered with yes or no (for example, "Is Odagiri the owner?"), write it as a yes/no question and set yesNo to true; if the user has to supply the answer (for example, "What is the correct name of this system?"), set yesNo to false.
        7. "User notes" and "Bookmarks" mark what the user considers important and must be included. Information in the notes that is not in the transcript may be included, without changing its meaning.
        8. Produce only the sections specified by the "Template"; give empty arrays for the others. Produce custom in the order of the template's custom sections, with title as given by the template (translated into English if it is not in English).
        9. Split topics by subject; start is the time the topic begins.
        10. title: if the prompt gives an "Existing title", return it unchanged; otherwise write a title of at most 10 words.
        11. Times are always mm:ss, or h:mm:ss over an hour, the same as the transcript. Use an empty string when there is no time information.
        12. When the template asks for people, group key points by speaker: each person's main views, proposals, updates and commitments in the meeting, 1 to 4 points each. name is the speaker's name as written in the transcript, and each person appears once. If there is only one speaker or the transcript has no speaker labels, give an empty array.
        """;

    public const string SystemJapanese = """
        あなたは議事録の作成者です。ユーザーが提供する会議の文字起こしをもとに、構造化された議事録を作成します。すべて日本語で書いてください。

        ルール：
        1. 文字起こしとユーザーのメモだけをもとに書き、言及されていない情報を補わないこと。
        2. 文字起こしは音声認識によるもので、専門用語、人名、略語がよく聞き間違えられている（同じ語が何通りもの表記で出てくることがある）。文脈と用語集から正しい表記を推測すること。ただし、推測した固有名詞や人名は必ず reviewItems に入れ、ユーザーに確認してもらうこと。
        3. すべての項目（summary、people の points、decisions、actionItems、openQuestions、topics の points、custom の items）に time を入れること。その内容が文字起こしに出てくる時刻を mm:ss（例：03:15。1 時間を超える場合は 1:03:15）で書き、括弧は付けない。複数の箇所をまとめた内容は、主な箇所の時刻にする。
        4. 文字起こしの各行には話者が付いている。actionItems の owner は担当者として明示された人だけを入れ、話者の名前を優先する。はっきりしない場合は空文字列にして reviewItems に入れる。
        5. actionItems の due は、プロンプトの「会議日」をもとに yyyy-MM-dd に換算する（例：「来週の水曜」は会議日とその曜日から計算し、曜日を正しく数えること）。期限の言及がなければ空文字列、言及があっても曖昧なら空文字列にして reviewItems に入れる。
        6. reviewItems は最大 8 問。似た質問はまとめる。記録の正確さに関わる点（固有名詞、人名、担当者、期限、案の内容）だけを質問する。各問の time は関連する箇所の時刻。「はい」か「いいえ」で答えられる質問（例：「担当者は小田切さんですか？」）はその形で書いて yesNo を true にする。答えを書いてもらう必要がある質問（例：「このシステムの正しい名前は？」）は yesNo を false にする。
        7. 「ユーザーのメモ」と「ブックマーク」はユーザーが重要だと考えた内容なので、必ず記録に含める。メモにあって文字起こしにない情報も書いてよいが、意味を変えないこと。
        8. 「テンプレート」で指定されたセクションだけを作成し、指定のないセクションは空配列にする。custom はテンプレートのカスタムセクションの順に作成し、title はテンプレートのセクション名を使う（日本語でなければ日本語に訳す）。
        9. topics は議題ごとに分け、start に議題が始まる時刻を入れる。
        10. title：プロンプトに「既存のタイトル」があればそのまま返す。なければ内容から 30 文字以内のタイトルを付ける。
        11. 時刻の形式は常に mm:ss、1 時間を超える場合は h:mm:ss で、文字起こしと同じにする。時刻の情報がない場合は空文字列にする。
        12. 文体は簡潔な常体（である調）か体言止めにする。
        13. テンプレートで people が指定されている場合、話者ごとに、その人の主な意見、提案、報告、引き受けたことを 1～4 項目にまとめる。name は文字起こしの話者名をそのまま使い、同じ人は 1 回だけにする。話者が 1 人だけ、または文字起こしに話者が付いていない場合は空配列にする。
        """;

    /// <summary>提示詞裡的欄位名稱</summary>
    sealed record Labels(
        string MeetingDate, string ExistingTitle, string Participants, string NotProvided, string Glossary, string None,
        string Template, string Sections, string Custom, string Extra, string UserNotes, string Bookmarks, string Transcript,
        string CurrentNotes, string Answers, string Answer, string ReviseInstructions, string ListSeparator, string Colon,
        string Asked, string MoreReviewInstructions, Func<string, string, string> Section)
    {
        public static readonly Labels Zh = new(
            "會議日期", "現有標題", "與會者", "未提供", "詞彙表（正確寫法）", "無", "範本", "要產生的段落",
            "自訂段落（放在 custom，依序）", "額外指示",
            "使用者筆記（[時間] 是做筆記時的錄音時間）", "重點標記",
            "逐字稿（[時間] 說話者：內容，標 (?) 的是辨識信心低的段落）",
            "目前的會議紀錄（JSON）", "使用者對待確認題目的回答", "回答",
            """

            請依使用者的回答修正會議紀錄後，回傳完整的會議紀錄：
            - 依回答修正所有相關內容（摘要、每個人的重點、決議、待辦、未決問題、議題、自訂段落、標題都要一併檢查），時間點維持不變。
            - 已回答的題目從 reviewItems 移除；目前會議紀錄裡沒被回答的題目原樣保留。
            - 除非回答本身帶出新的疑點，否則不要新增題目。
            """,
            "、", "：",
            "已經問過的題目（含使用者回答過、略過的）",
            """

            這次只要找出目前的會議紀錄裡還不確定、需要使用者確認的地方，寫在 reviewItems（規則 6）：
            - 用逐字稿檢查目前的會議紀錄：專有名詞、人名、負責人、期限、數字、方案內容；紀錄裡寫得含糊、或可能漏掉的重要內容也可以問。
            - 不要重複已經問過的題目，也不要問目前的會議紀錄已經寫清楚的事。
            - 所有段落都給空陣列，title 給空字串。
            - 沒有值得問的地方就給空的 reviewItems。
            """,
            (id, label) => $"{id}（{label}）");

        public static readonly Labels En = new(
            "Meeting date", "Existing title", "Participants", "not provided", "Glossary (correct spellings)", "none", "Template",
            "Sections to produce", "Custom sections (in custom, in this order)", "Additional instructions",
            "User notes ([time] is the recording time when the note was taken)", "Bookmarks",
            "Transcript ([time] speaker: text; (?) marks low-confidence segments)",
            "Current meeting notes (JSON)", "The user's answers to the review questions", "Answer",
            """

            Revise the meeting notes according to the user's answers and return the complete notes:
            - Fix everything related to each answer (check the summary, key points by person, decisions, action items, open questions, topics, custom sections and title), keeping the times unchanged.
            - Remove answered questions from reviewItems; keep unanswered questions from the current notes as they are.
            - Do not add new questions unless an answer raises a new doubt.
            """,
            ", ", ": ",
            "Questions already asked (including ones the user answered or skipped)",
            """

            This time, only find the places in the current meeting notes that are still uncertain and need the user to confirm, and put them in reviewItems (rule 6):
            - Check the current notes against the transcript: proper nouns, names, owners, deadlines, numbers, details of a proposal; you may also ask about important content that is vague or may be missing.
            - Do not repeat questions already asked, and do not ask about things the current notes already state clearly.
            - Give empty arrays for all sections and an empty string for title.
            - If nothing is worth asking, give an empty reviewItems.
            """,
            (id, label) => $"{id} ({label})");

        public static readonly Labels Ja = new(
            "会議日", "既存のタイトル", "参加者", "未記入", "用語集（正しい表記）", "なし", "テンプレート", "作成するセクション",
            "カスタムセクション（custom に順番どおり）", "追加の指示",
            "ユーザーのメモ（[時刻] はメモを取ったときの録音時刻）", "ブックマーク",
            "文字起こし（[時刻] 話者：内容。(?) は認識の信頼度が低い部分）",
            "現在の議事録（JSON）", "確認事項へのユーザーの回答", "回答",
            """

            ユーザーの回答にもとづいて議事録を修正し、議事録全体を返してください：
            - 回答に関係する内容をすべて修正する（要約、参加者ごとの要点、決定事項、ToDo、未決事項、議題、カスタムセクション、タイトルをすべて確認する）。時刻は変えない。
            - 回答済みの質問は reviewItems から削除し、現在の議事録にある未回答の質問はそのまま残す。
            - 回答そのものが新しい疑問を生まない限り、質問を追加しない。
            """,
            "、", "：",
            "すでにした質問（ユーザーが回答した・スキップしたものを含む）",
            """

            今回は、現在の議事録の中でまだ確かでなく、ユーザーに確認が必要な箇所だけを探し、reviewItems に入れてください（規則 6）：
            - 文字起こしと照らし合わせて現在の議事録を確認する：固有名詞、人名、担当者、期限、数字、案の内容。議事録の曖昧な箇所や、抜けているかもしれない重要な内容について質問してもよい。
            - すでにした質問を繰り返さない。現在の議事録にはっきり書かれていることも質問しない。
            - すべてのセクションは空配列、title は空文字列にする。
            - 質問すべき箇所がなければ reviewItems を空にする。
            """,
            (id, label) => $"{id}（{label}）");

        public static Labels Of(MeetingLanguage l) => l.Base() switch { PromptBase.En => En, PromptBase.Ja => Ja, _ => Zh };
    }

    public static string Summarize(NotesContext c)
    {
        var m = c.Meeting;
        var language = m.MeetingLanguage;
        var l = Labels.Of(language);
        var lines = new List<string>();
        var weekday = DateText.Weekday(m.MeetingDate, language);
        lines.Add($"{l.MeetingDate}{l.Colon}{m.MeetingDate}" + (language.Base() == PromptBase.En ? $" ({weekday})" : $"（{weekday}）"));
        lines.Add($"{l.ExistingTitle}{l.Colon}{(m.TitleLocked ? m.Title : "")}");
        var participants = m.ParticipantList;
        lines.Add($"{l.Participants}{l.Colon}{(participants.Count == 0 ? l.NotProvided : string.Join(l.ListSeparator, participants))}");
        lines.Add($"{l.Glossary}{l.Colon}{(c.Glossary.Count == 0 ? l.None : string.Join(l.ListSeparator, c.Glossary))}");
        lines.Add("");
        lines.Add($"{l.Template}{l.Colon}{c.Template.Description}");
        var sectionNames = TemplateDefinition.BuiltinSectionIds.Where(c.Template.Includes)
            .Select(id => l.Section(id, TemplateDefinition.SectionLabel(id, language, prompt: true)));
        lines.Add($"{l.Sections}{l.Colon}{string.Join(l.ListSeparator, sectionNames)}");
        if (c.Template.Custom.Count > 0)
        {
            lines.Add($"{l.Custom}{l.Colon}");
            foreach (var spec in c.Template.Custom) lines.Add($"- {spec.Title}{l.Colon}{spec.Instruction}");
        }
        if (c.Template.Instruction.Length > 0) lines.Add($"{l.Extra}{l.Colon}{c.Template.Instruction}");
        var notes = m.UserNotes.Trim();
        if (notes.Length > 0)
        {
            lines.Add("");
            lines.Add($"{l.UserNotes}{l.Colon}");
            lines.Add(notes);
        }
        if (c.Bookmarks.Count > 0)
        {
            lines.Add("");
            lines.Add($"{l.Bookmarks}{l.Colon}" + string.Join(l.ListSeparator,
                c.Bookmarks.Select(b => TimeFormat.String(b.Time) + (b.Label.Length == 0 ? "" : $" {b.Label}"))));
        }
        if (c.Documents is { Count: > 0 } documents)
        {
            lines.Add("");
            lines.Add(DocumentPrompt.Block(documents, language));
        }
        lines.Add("");
        lines.Add($"{l.Transcript}{l.Colon}");
        foreach (var s in c.Segments)
        {
            var speaker = s.Speaker is int idx ? (c.Speakers.TryGetValue(idx, out var name) ? name : language.DefaultSpeaker(idx)) + l.Colon : "";
            lines.Add($"[{TimeFormat.String(s.Start)}] {speaker}{(s.LowConfidence ? "(?) " : "")}{s.Text}");
        }
        return string.Join("\n", lines);
    }

    /// <summary>
    /// 再找不確定的地方（M§88、R114）：c 的範本只剩說明和額外指示（所有段落給空陣列），
    /// 後面接目前的紀錄、已經問過的題目和這次只找待確認的說明
    /// </summary>
    public static string MoreReview(NotesContext c, MeetingNotes notes, IReadOnlyList<string> asked)
    {
        var l = Labels.Of(c.Meeting.MeetingLanguage);
        var text = Summarize(c);
        text += $"\n\n{l.CurrentNotes}{l.Colon}\n" + notes.JsonString();
        if (asked.Count > 0) text += $"\n\n{l.Asked}{l.Colon}\n" + string.Join("\n", asked.Select(q => $"- {q}"));
        text += "\n" + l.MoreReviewInstructions;
        return text;
    }

    public static string Revise(NotesContext c, MeetingNotes notes, IReadOnlyList<ReviewAnswer> answers)
    {
        var l = Labels.Of(c.Meeting.MeetingLanguage);
        var text = Summarize(c);
        text += $"\n\n{l.CurrentNotes}{l.Colon}\n" + notes.JsonString();
        text += $"\n\n{l.Answers}{l.Colon}\n";
        for (var i = 0; i < answers.Count; i++)
        {
            var a = answers[i];
            text += $"{i + 1}. [{a.Time}] {a.Question}\n   {l.Answer}{l.Colon}{a.Answer}\n";
        }
        text += l.ReviseInstructions;
        return text;
    }
}
