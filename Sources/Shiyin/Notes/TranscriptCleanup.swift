import Foundation

/// 精簡逐字稿（R96、design §70）：請整理工具去掉贅字、重複、說到一半改口的部分，一句一句對回原本的段落。
/// 不改意思、不摘要、不合併或拆開句子；整句都是贅字時給空字串（畫面上不顯示那一句）
enum TranscriptCleanup {
    /// 每次送出的句數（同校正，design §17.4）
    static let chunkSize = 120

    /// 只送每一句的文字，不送說話者的名字（GitHub #42）：一句一句去贅字用不到是誰說的，模型看不到名字就不會把名字寫回來
    struct Context {
        var language: MeetingLanguage
        var segments: [String]
        /// 這場存的是簡體（R71 的「中文的字」選簡體）：比較時不分繁簡
        var simplified = false
    }

    /// 精簡只能刪字、補標點：結果裡不是從原文來的字最多幾個（design §70）。0：一個字都不能加，多一個「不」意思就反了；
    /// 模型順手改了錯字的那一句也照原文（寧可少精簡一句，不顯示改過意思的句子）
    static let maxAdded = 0

    struct Line: Codable, Hashable {
        /// 句子在整份逐字稿裡的位置（從 0 開始）
        var segment: Int
        var text: String
    }

    static let jsonSchema = """
    {"type":"object","additionalProperties":false,"required":["lines"],"properties":{"lines":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["segment","text"],"properties":{"segment":{"type":"integer"},"text":{"type":"string"}}}}}}
    """

    /// 工具說明是給模型看的，不是介面文字
    static let format = LLMClient.OutputFormat(schema: jsonSchema, toolName: "save_clean_transcript",
                                               toolDescription: "Save the cleaned-up transcript lines")

    // MARK: 提示詞（中文、英文、日文各一份，design §16.5、§18.4）

    /// 共用別的語言那份的精調語言（粵語）最後接一段逐字稿的說明（同校正，design §41.2）
    static func system(_ language: MeetingLanguage) -> String {
        let text = language.prompt(zh: systemChinese, en: systemEnglish, ja: systemJapanese)
        guard let note = language.profile.transcriptNote?.correction else { return text }
        return text + "\n\n" + note
    }

    private static let systemChinese = """
    你是會議逐字稿的編輯。逐字稿是語音辨識自動產生的口語，你的工作是把每一句整理成好讀的版本。

    規則：
    1. 去掉贅字和口頭禪（嗯、呃、啊、那個、就是、然後、對對對這類沒有意思的用法）、重複的字詞、說到一半改口的部分（只留改口後的說法）。
    2. 不改意思、不摘要、不補沒說的內容、不翻譯；專有名詞、人名、數字、日期照原文。每一句獨立整理，不要把兩句合併或把一句拆開。
    3. 可以補上或整理標點，讓句子通順。
    4. segment 填句首的編號；整句都是贅字（例如「嗯。」「對對對。」）時 text 給空字串。
    5. 只回傳有改的句子；不用改的句子不要列。
    """

    private static let systemEnglish = """
    You edit meeting transcripts. The transcript is spoken language produced by speech recognition; make each line easy to read.

    Rules:
    1. Remove filler words and verbal tics (um, uh, like, you know, I mean, so, when they carry no meaning), repeated words, and false starts (keep only what the speaker settled on).
    2. Do not change the meaning, summarize, add anything that wasn't said, or translate; keep names, numbers and dates as they are. Clean each line on its own; do not merge lines or split a line.
    3. You may add or fix punctuation so the line reads well.
    4. Put the number at the start of the line in "segment". If the whole line is filler (for example "Um." or "Yeah, yeah."), set "text" to an empty string.
    5. Return only the lines you changed; leave out lines that need no changes.
    """

    private static let systemJapanese = """
    あなたは会議の文字起こしの編集者です。文字起こしは音声認識で作られた話し言葉です。各行を読みやすく整えてください。

    ルール：
    1. フィラーや口癖（えー、あのー、えっと、まあ、なんか など意味のない使い方）、繰り返し、言い直しの前半（言い直した後だけを残す）を取り除く。
    2. 意味を変えない。要約しない。言っていない内容を足さない。翻訳しない。固有名詞、人名、数字、日付は原文のまま。各行は独立して整え、行をまとめたり分けたりしない。
    3. 読みやすくなるように句読点を補ったり整えたりしてよい。
    4. segment には行頭の番号を入れる。行全体がフィラー（例：「えー。」「はいはい。」）なら text は空文字列にする。
    5. 変更した行だけを返し、変更のない行は含めない。
    """

    static func prompt(_ c: Context, range: Range<Int>) -> String {
        let l = c.language
        var lines = [l.prompt(zh: "逐字稿（每行開頭的數字是句子編號，segment 欄位填這個數字）：",
                              en: "Transcript (the number at the start of each line is the line number; put it in the \"segment\" field):",
                              ja: "文字起こし（各行の先頭の数字は行番号。segment 欄にこの数字を入れる）：")]  // l10n-skip
        for i in range { lines.append("[\(i)] \(c.segments[i])") }
        return lines.joined(separator: "\n")
    }

    // MARK: 送出與驗證

    /// 分段送出，回傳「第幾句 → 精簡後的文字」（只有改過的句子；空字串是整句都是贅字）；onProgress 回報 0～1
    @MainActor
    static func clean(_ context: Context, provider: LLMProvider, model: String,
                      onStart: (Subprocess) -> Void, onProgress: (Double) -> Void) async throws -> [Int: String] {
        var result: [Int: String] = [:]
        let count = context.segments.count
        var start = 0
        while start < count {
            let range = start..<min(start + chunkSize, count)
            let data = try await LLMClient.generateJSON(provider: provider, model: model, system: system(context.language),
                                                        prompt: prompt(context, range: range), format: format, onStart: onStart)
            struct Output: Decodable { var lines: [Line] }
            let output: Output
            do { output = try JSONDecoder().decode(Output.self, from: data) }
            catch { throw LLMError.badOutput(error.localizedDescription + provider.badOutputHint) }
            for line in validate(output.lines, context: context, range: range) { result[line.segment] = line.text }
            start = range.upperBound
            onProgress(Double(start) / Double(count))
        }
        return result
    }

    /// 丟掉不能用的句子：編號不在這一批、同一句重複（留第一個）、跟原文一樣、比原文長太多、加了原文沒有的字（模型在補字、改寫、翻譯，
    /// 那一句照原文）。模型的輸出管不住，不合格就不用，不去猜它做了什麼再修；只有我們自己放在行首的編號被照抄時先拿掉。
    /// 簡體的會議（context.simplified）比較時不分繁簡（R71）：存的是簡體、提示詞是繁體，模型常照繁體寫回來，只差字形不算改字
    /// （存的時候照設定轉）。繁體的會議照字比：「週」改成「周」也是改字
    static func validate(_ raw: [Line], context: Context, range: Range<Int>) -> [Line] {
        var seen = Set<Int>()
        return raw.compactMap { item in
            guard range.contains(item.segment), seen.insert(item.segment).inserted else { return nil }
            let original = context.segments[item.segment]
            let text = stripEcho(item.text.trimmingCharacters(in: .whitespacesAndNewlines), speaker: nil, original: original)
            let (a, b) = context.simplified ? (ChineseScript.toSimplified(text), ChineseScript.toSimplified(original)) : (text, original)
            guard a != b, text.count <= original.count + max(10, original.count / 5),
                  addedCount(a, original: b) <= maxAdded else { return nil }
            return Line(segment: item.segment, text: text)
        }
    }

    /// 結果裡有幾個字不是從原文來的：只看字母、數字（標點、空白、符號不算，英文不分大小寫），照順序對（最長共同子序列）。
    /// 去贅字、刪掉改口的前半、補標點都是 0；補了原文沒有的詞、換了說法、翻成別的語言就會有
    static func addedCount(_ cleaned: String, original: String) -> Int {
        let a = letters(cleaned), b = letters(original)
        guard !a.isEmpty, !b.isEmpty else { return a.count }
        var previous = [Int](repeating: 0, count: b.count + 1), current = previous
        for x in a {
            for (j, y) in b.enumerated() { current[j + 1] = x == y ? previous[j] + 1 : max(previous[j + 1], current[j]) }
            swap(&previous, &current)
        }
        return a.count - previous[b.count]
    }

    /// 字母、數字、附加符號的 Unicode 純量；先做 NFKC（全形半形、組合字元的寫法不同不算改字），A～Z 換成小寫
    private static func letters(_ text: String) -> [UInt32] {
        text.precomposedStringWithCompatibilityMapping.unicodeScalars.compactMap { scalar in
            switch scalar.properties.generalCategory {
            case .uppercaseLetter, .lowercaseLetter, .titlecaseLetter, .modifierLetter, .otherLetter,
                 .nonspacingMark, .spacingMark, .enclosingMark, .decimalNumber, .letterNumber, .otherNumber:
                return (65...90).contains(scalar.value) ? scalar.value + 32 : scalar.value
            default: return nil
            }
        }
    }

    /// 開頭的「[數字]」、「說話者＋冒號」拿掉；原文本來就這樣開頭的不動。冒號全形半形都算，後面的空白一起拿掉。
    /// 兩個用途：行首的編號是我們自己加的，模型照抄時拿掉（validate）；5.5.3 以前連說話者的名字一起送，模型有時把名字寫回來
    /// （GitHub #42），那時存下來的精簡版讀出來時拿掉（stripEchoes）
    static func stripEcho(_ text: String, speaker: String?, original: String) -> String {
        let blank: (Character) -> Bool = { $0 == " " || $0 == "\u{3000}" || $0 == "\t" }
        // 開頭是「[數字]」的話回傳後面的；不是就 nil
        func afterNumber(_ s: Substring) -> Substring? {
            guard s.hasPrefix("["), let close = s.firstIndex(of: "]") else { return nil }
            let digits = s[s.index(after: s.startIndex)..<close]
            guard !digits.isEmpty, digits.allSatisfy({ ("0"..."9").contains($0) }) else { return nil }
            return s[s.index(after: close)...].drop(while: blank)
        }
        // 開頭是「說話者＋冒號」的話回傳後面的
        func afterSpeaker(_ s: Substring) -> Substring? {
            guard let speaker, !speaker.isEmpty, s.hasPrefix(speaker) else { return nil }
            let after = s.dropFirst(speaker.count).drop(while: blank)
            guard let colon = after.first, colon == "：" || colon == ":" else { return nil }  // l10n-skip
            return after.dropFirst().drop(while: blank)
        }
        var rest = Substring(text)
        if let after = afterNumber(rest), afterNumber(Substring(original)) == nil { rest = after }
        if let after = afterSpeaker(rest), afterSpeaker(Substring(original)) == nil { rest = after }
        return String(rest)
    }

    /// 已經存下來的精簡版（修正前產生的）讀出來時也拿掉照抄的行首。names：說話者編號 → 名字（沒取名的用預設的「說話者 N」）；
    /// 中文會議存的時候可能轉過簡體，兩種寫法的名字都試
    static func stripEchoes(_ lines: [Int64: String], segments: [Segment], names: [Int: String], language: MeetingLanguage) -> [Int64: String] {
        guard !lines.isEmpty else { return lines }
        var result = lines
        // 每個說話者的兩種寫法只算一次（一場會議只有幾個人，段落可能有幾千句）
        var spellings: [Int: (String, String)] = [:]
        for segment in segments {
            guard let id = segment.id, let text = lines[id], !text.isEmpty, let idx = segment.speaker else { continue }
            let (name, simplified) = spellings[idx] ?? {
                let name = names[idx] ?? language.defaultSpeaker(idx)
                let pair = (name, ChineseScript.toSimplified(name))
                spellings[idx] = pair
                return pair
            }()
            var cleaned = stripEcho(text, speaker: name, original: segment.text)
            if cleaned == text { cleaned = stripEcho(text, speaker: simplified, original: segment.text) }
            if cleaned != text { result[id] = cleaned }
        }
        return result
    }
}
