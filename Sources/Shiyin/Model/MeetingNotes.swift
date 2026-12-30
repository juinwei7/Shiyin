import Foundation

/// 會議紀錄 v2（design §8.1）：每一條都帶錄音時間點（R6.4）。
/// 讀取時相容 v1：字串陣列會轉成 `Item(text:, time: "")`。
struct MeetingNotes: Codable, Hashable {
    struct Item: Codable, Hashable {
        var text: String
        var time: String

        init(text: String, time: String = "") {
            self.text = text
            self.time = time
        }

        init(from decoder: Decoder) throws {
            if let single = try? decoder.singleValueContainer(), let string = try? single.decode(String.self) {
                self.init(text: string)
                return
            }
            let c = try decoder.container(keyedBy: CodingKeys.self)
            self.init(text: try c.decode(String.self, forKey: .text), time: TimeFormat.clean((try? c.decode(String.self, forKey: .time)) ?? ""))
        }
    }

    /// 比對待確認的題目是不是問過了用（design §88）：去掉所有空白
    static func questionKey(_ question: String) -> String {
        question.filter { !$0.isWhitespace }
    }

    /// 依回答修正的結果拿掉修正期間被確認、略過的題目（開始時有、存的時候紀錄裡已經沒有）：整份換掉時不然又跑回來
    /// （前一批還在修正時又送出，design §31.2、GitHub #41）。
    /// 題目沒有編號，照文字一題對一題，都對不到的才是處理掉的。期間改過名的，紀錄裡的題目不一定跟著改（人物頁改名不改紀錄、
    /// 兩位同名只改一位，design §21.6），所以對三次：把開始時的名字換成現在的（renamed）、原樣、把名字都當成同一個字（speakers）。
    /// simplified：這一份是簡體，紀錄裡的名字可能是繁體，都轉成簡體再比
    mutating func dropReviewItems(resolvedBetween start: MeetingNotes, and current: MeetingNotes, renamed: [String: String] = [:],
                                  speakers: Set<String> = [], simplified: Bool = false, isDefaultName: (String) -> Bool = { _ in false }) {
        let script: (String) -> String = simplified ? ChineseScript.toSimplified : { $0 }
        func keys(_ notes: MeetingNotes, _ names: [String: String] = [:]) -> [String] {
            let names = Dictionary(names.map { (script($0), script($1)) }) { first, _ in first }
            let replace = Self.replacement(of: names, isDefaultName: isDefaultName) ?? { $0 }
            return notes.reviewItems.map { Self.questionKey(replace(script($0.question))) }
        }
        let anyone = Dictionary(uniqueKeysWithValues: speakers.map { ($0, "\u{FFFC}") })
        let before = keys(start), now = keys(current)
        var open = Array(before.indices), left = Array(now.indices), kept: Set<String> = []
        for (old, new) in [(keys(start, renamed), now), (before, now), (keys(start, anyone), keys(current, anyone))] {
            var unmatched: [Int] = []
            for i in open {
                guard let j = left.firstIndex(where: { new[$0] == old[i] }) else { unmatched.append(i); continue }
                left.remove(at: j)
                kept.insert(before[i])
            }
            open = unmatched
        }
        let resolved = Set(open.map { before[$0] }).subtracting(kept)
        guard !resolved.isEmpty else { return }
        reviewItems.removeAll { resolved.contains(Self.questionKey(script($0.question))) }
    }

    struct Topic: Codable, Hashable {
        var title: String
        var start: String
        var points: [Item]

        init(title: String, start: String, points: [Item]) {
            self.title = title
            self.start = start
            self.points = points
        }

        init(from decoder: Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            title = (try? c.decode(String.self, forKey: .title)) ?? ""
            start = TimeFormat.clean((try? c.decode(String.self, forKey: .start)) ?? "")
            points = (try? c.decode([Item].self, forKey: .points)) ?? []
        }
    }

    struct ActionItem: Codable, Hashable {
        var owner: String
        var task: String
        var due: String
        var time: String

        init(owner: String, task: String, due: String, time: String = "") {
            self.owner = owner
            self.task = task
            self.due = due
            self.time = time
        }

        init(from decoder: Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            owner = (try? c.decode(String.self, forKey: .owner)) ?? ""
            task = (try? c.decode(String.self, forKey: .task)) ?? ""
            due = (try? c.decode(String.self, forKey: .due)) ?? ""
            time = TimeFormat.clean((try? c.decode(String.self, forKey: .time)) ?? "")
        }
    }

    struct CustomSection: Codable, Hashable {
        var title: String
        var items: [Item]
    }

    /// 每個人的重點（R92、design §66）：name 是逐字稿裡的說話者名稱
    struct Person: Codable, Hashable {
        var name: String
        var points: [Item]

        init(name: String, points: [Item]) {
            self.name = name
            self.points = points
        }

        init(from decoder: Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            name = (try? c.decode(String.self, forKey: .name)) ?? ""
            points = (try? c.decode([Item].self, forKey: .points)) ?? []
        }
    }

    struct ReviewItem: Codable, Hashable {
        var time: String
        var question: String
        /// 能用是或否回答（R32、design §27）：畫面上給「是」「不是」的按鈕
        var yesNo: Bool

        init(time: String, question: String, yesNo: Bool = false) {
            self.time = time
            self.question = question
            self.yesNo = yesNo
        }

        init(from decoder: Decoder) throws {
            let c = try decoder.container(keyedBy: CodingKeys.self)
            time = TimeFormat.clean((try? c.decode(String.self, forKey: .time)) ?? "")
            question = (try? c.decode(String.self, forKey: .question)) ?? ""
            yesNo = (try? c.decode(Bool.self, forKey: .yesNo)) ?? false
        }

        private enum CodingKeys: String, CodingKey { case time, question, yesNo }

        /// yesNo 是 false 時不寫：以前的會議紀錄、沒有是非題的會議紀錄存起來跟以前一字不差
        func encode(to encoder: Encoder) throws {
            var c = encoder.container(keyedBy: CodingKeys.self)
            try c.encode(time, forKey: .time)
            try c.encode(question, forKey: .question)
            if yesNo { try c.encode(true, forKey: .yesNo) }
        }
    }

    var title: String
    var summary: [Item]
    var decisions: [Item]
    var actionItems: [ActionItem]
    var openQuestions: [Item]
    var topics: [Topic]
    var custom: [CustomSection]
    var reviewItems: [ReviewItem]
    var people: [Person]

    init(title: String = "", summary: [Item] = [], decisions: [Item] = [], actionItems: [ActionItem] = [],
         openQuestions: [Item] = [], topics: [Topic] = [], custom: [CustomSection] = [], reviewItems: [ReviewItem] = [],
         people: [Person] = []) {
        self.title = title
        self.summary = summary
        self.decisions = decisions
        self.actionItems = actionItems
        self.openQuestions = openQuestions
        self.topics = topics
        self.custom = custom
        self.reviewItems = reviewItems
        self.people = people
    }

    private enum CodingKeys: String, CodingKey { case title, summary, decisions, actionItems, openQuestions, topics, custom, reviewItems, people }

    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        title = (try? c.decode(String.self, forKey: .title)) ?? ""
        summary = (try? c.decode([Item].self, forKey: .summary)) ?? []
        decisions = (try? c.decode([Item].self, forKey: .decisions)) ?? []
        actionItems = (try? c.decode([ActionItem].self, forKey: .actionItems)) ?? []
        openQuestions = (try? c.decode([Item].self, forKey: .openQuestions)) ?? []
        custom = (try? c.decode([CustomSection].self, forKey: .custom)) ?? []
        reviewItems = (try? c.decode([ReviewItem].self, forKey: .reviewItems)) ?? []
        topics = (try? c.decode([Topic].self, forKey: .topics)) ?? []
        people = (try? c.decode([Person].self, forKey: .people)) ?? []
    }

    /// people 是空的時不寫（design §66）：以前的會議紀錄、沒有這一段的會議紀錄存起來跟以前一字不差。
    /// 以前定期會議的 followUps（design §73，D177 拿掉）不讀不寫
    func encode(to encoder: Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(title, forKey: .title)
        try c.encode(summary, forKey: .summary)
        try c.encode(decisions, forKey: .decisions)
        try c.encode(actionItems, forKey: .actionItems)
        try c.encode(openQuestions, forKey: .openQuestions)
        try c.encode(topics, forKey: .topics)
        try c.encode(custom, forKey: .custom)
        try c.encode(reviewItems, forKey: .reviewItems)
        if !people.isEmpty { try c.encode(people, forKey: .people) }
    }

    func jsonString() -> String {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
        return String(data: (try? encoder.encode(self)) ?? Data(), encoding: .utf8) ?? "{}"
    }

    var isEmpty: Bool {
        summary.isEmpty && decisions.isEmpty && actionItems.isEmpty && openQuestions.isEmpty && topics.isEmpty && custom.isEmpty && people.isEmpty
    }

    /// 全文取代：對每一個字串值做區分大小寫的單純取代
    func replacing(_ find: String, with replacement: String) -> MeetingNotes {
        mappingText { $0.replacingOccurrences(of: find, with: replacement) }
    }

    /// 說話者改名後，會議紀錄裡的舊名字換成新名字（design §21.6）。
    /// 舊名字是「說話者 1」這種預設名稱時，後面不能接數字，「說話者 1」不會換到「說話者 10」。
    /// simplified：「中文的字」是簡體（written(_:simplified:)）。繁體的會議不找簡體的寫法：「俊傑」「俊杰」可能是兩個人
    func replacingSpeakerName(_ old: String, with new: String, isDefaultName: Bool, simplified: Bool = false) -> MeetingNotes {
        guard isDefaultName || simplified || new.contains(old) else { return replacing(old, with: new) }
        let written = Self.written(old, simplified: simplified)
        var renamed = [old: new]
        renamed[written] = new
        return replacingSpeakerNames(renamed, simplified: simplified) { isDefaultName && ($0 == old || $0 == written) }
    }

    /// 說話者的名字（照打的，可能是繁體）在紀錄裡的寫法：「中文的字」是簡體時紀錄整份轉過（design §47.2）。
    /// 一個字的照原樣、不去找：「葉」的「叶」也是「茶叶」的「叶」，「昇」的「升」也是「升级」的「升」
    static func written(_ name: String, simplified: Bool) -> String {
        simplified && name.count > 1 ? ChineseScript.toSimplified(name) : name
    }

    /// 好幾位說話者的名字一起換（整理的期間改了名，design §21.6）：舊名字 → 新名字，一次掃過，兩個人的名字對調也不會變成同一個人。
    /// 沒改的名字也放進來（新舊一樣），長的先比：「小明」改了名，不會動到另一位「小明哥」；已經寫成新名字的也不動
    /// （「小明」改成「王小明」，原本就寫「王小明」的不會變成「王王小明」）。預設名稱、simplified 的規則同上
    func replacingSpeakerNames(_ renamed: [String: String], simplified: Bool = false, isDefaultName: (String) -> Bool) -> MeetingNotes {
        Self.replacement(of: renamed, simplified: simplified, isDefaultName: isDefaultName).map(mappingText) ?? self
    }

    /// 上面那個規則用在一段文字上；沒有人改名是 nil
    private static func replacement(of renamed: [String: String], simplified: Bool = false, isDefaultName: (String) -> Bool) -> ((String) -> String)? {
        let changed = renamed.filter { $0.key != $0.value && !$0.key.isEmpty }.keys
        guard !changed.isEmpty else { return nil }
        var names = renamed
        for new in Set(renamed.values).sorted() {
            if names[new] == nil { names[new] = new }
            guard simplified else { continue }
            // 新名字的簡體寫法裡有要換的舊名字（「志豪」改成「陳志豪」時的「陈志豪」）：整個換，不然會疊兩次。
            // 沒有的不碰：「俊傑」的「俊杰」可能是另一個人，「葉」的「叶」也是「茶叶」的「叶」
            let written = ChineseScript.toSimplified(new)
            if names[written] == nil, changed.contains(where: { written.contains($0) }) { names[written] = new }
        }
        let pattern = names.keys.filter { !$0.isEmpty }.sorted { ($0.utf16.count, $0) > ($1.utf16.count, $1) }
            .map { NSRegularExpression.escapedPattern(for: $0) + (isDefaultName($0) ? "(?![0-9])" : "") }.joined(separator: "|")
        guard !pattern.isEmpty, let regex = try? NSRegularExpression(pattern: pattern) else { return nil }
        return { text in
            let source = text as NSString
            var result = "", copied = 0
            for match in regex.matches(in: text, range: NSRange(location: 0, length: source.length)) {
                let found = source.substring(with: match.range)
                result += source.substring(with: NSRange(location: copied, length: match.range.location - copied)) + (names[found] ?? found)
                copied = NSMaxRange(match.range)
            }
            return result + source.substring(from: copied)
        }
    }

    /// 每一個文字欄位轉成簡體（design §47.2）
    func simplified() -> MeetingNotes { mappingText(ChineseScript.toSimplified) }

    /// 每一個文字欄位都套用 transform（時間點不變）
    private func mappingText(_ r: (String) -> String) -> MeetingNotes {
        func ri(_ i: Item) -> Item { Item(text: r(i.text), time: i.time) }
        return MeetingNotes(
            title: r(title),
            summary: summary.map(ri),
            decisions: decisions.map(ri),
            actionItems: actionItems.map { ActionItem(owner: r($0.owner), task: r($0.task), due: $0.due, time: $0.time) },
            openQuestions: openQuestions.map(ri),
            topics: topics.map { Topic(title: r($0.title), start: $0.start, points: $0.points.map(ri)) },
            custom: custom.map { CustomSection(title: r($0.title), items: $0.items.map(ri)) },
            reviewItems: reviewItems.map { ReviewItem(time: $0.time, question: r($0.question), yesNo: $0.yesNo) },
            people: people.map { Person(name: r($0.name), points: $0.points.map(ri)) })
    }

    /// 給搜尋索引用的純文字
    var plainText: String {
        var lines = [title]
        lines += summary.map(\.text) + decisions.map(\.text) + openQuestions.map(\.text)
        for person in people { lines.append(person.name); lines += person.points.map(\.text) }
        lines += actionItems.map { "\($0.owner) \($0.task) \($0.due)" }
        for topic in topics { lines.append(topic.title); lines += topic.points.map(\.text) }
        for section in custom { lines.append(section.title); lines += section.items.map(\.text) }
        lines += reviewItems.map(\.question)
        return lines.filter { !$0.isEmpty }.joined(separator: "\n")
    }

    // 段落的「拷貝這一段」（R155、GitHub #53）：只有內容、每條一行，不帶段落標題和時間點（同在畫面上選取那些字）

    static func copyText(_ items: [Item]) -> String { items.map(\.text).joined(separator: "\n") }

    /// 待辦：負責人、事項、期限用 tab 分開，貼到試算表是三欄
    static func copyText(_ items: [ActionItem]) -> String {
        items.map { "\($0.owner)\t\($0.task)\t\($0.due)" }.joined(separator: "\n")
    }

    /// 議題：名稱一行、下面是它的重點，議題之間空一行
    static func copyText(_ topics: [Topic]) -> String {
        topics.map { ([$0.title] + $0.points.map(\.text)).joined(separator: "\n") }.joined(separator: "\n\n")
    }

    // 給 Claude --json-schema、Codex --output-schema、OpenAI strict json_schema、Anthropic tool input_schema。
    // 不用 $ref／$defs：不是每個服務都支援，條目的定義直接展開
    static let jsonSchema: String = {
        let items = #"{"type":"array","items":{"type":"object","additionalProperties":false,"required":["text","time"],"properties":{"text":{"type":"string"},"time":{"type":"string"}}}}"#
        return #"{"type":"object","additionalProperties":false,"required":["title","summary","people","decisions","actionItems","openQuestions","topics","custom","reviewItems"],"properties":{"title":{"type":"string"},"summary":"# + items
            + #","people":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["name","points"],"properties":{"name":{"type":"string"},"points":"# + items + #"}}}"#
            + #","decisions":"# + items
            + #","actionItems":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["owner","task","due","time"],"properties":{"owner":{"type":"string"},"task":{"type":"string"},"due":{"type":"string"},"time":{"type":"string"}}}}"#
            + #","openQuestions":"# + items
            + #","topics":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["title","start","points"],"properties":{"title":{"type":"string"},"start":{"type":"string"},"points":"# + items + #"}}}"#
            + #","custom":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["title","items"],"properties":{"title":{"type":"string"},"items":"# + items + #"}}}"#
            + #","reviewItems":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["time","question","yesNo"],"properties":{"time":{"type":"string"},"question":{"type":"string"},"yesNo":{"type":"boolean"}}}}}}"#
    }()
}

extension MeetingNotes {
    /// 一條紀錄的文字（待辦是事項）；位置不在了是 nil（R100、design §74）
    func text(at ref: NoteItemRef) -> String? {
        switch ref {
        case .summary(let i): return summary.indices.contains(i) ? summary[i].text : nil
        case .decisions(let i): return decisions.indices.contains(i) ? decisions[i].text : nil
        case .actionItems(let i): return actionItems.indices.contains(i) ? actionItems[i].task : nil
        case .openQuestions(let i): return openQuestions.indices.contains(i) ? openQuestions[i].text : nil
        case .topicPoint(let t, let p): return topics.indices.contains(t) && topics[t].points.indices.contains(p) ? topics[t].points[p].text : nil
        case .custom(let c, let i): return custom.indices.contains(c) && custom[c].items.indices.contains(i) ? custom[c].items[i].text : nil
        case .person(let p, let i): return people.indices.contains(p) && people[p].points.indices.contains(i) ? people[p].points[i].text : nil
        }
    }

    /// 一條紀錄文字以外的：時間點、負責人、期限、在哪一組。文字一樣的有好幾條時分得出是哪一條；位置不在了是空的
    private func details(at ref: NoteItemRef) -> [String] {
        guard text(at: ref) != nil else { return [] }
        switch ref {
        case .summary(let i): return [summary[i].time]
        case .decisions(let i): return [decisions[i].time]
        case .actionItems(let i): return [actionItems[i].time, actionItems[i].owner, actionItems[i].due]
        case .openQuestions(let i): return [openQuestions[i].time]
        case .topicPoint(let t, let p): return [topics[t].points[p].time, topics[t].title]
        case .custom(let c, let i): return [custom[c].items[i].time, custom[c].title]
        case .person(let p, let i): return [people[p].points[i].time, people[p].name]
        }
    }

    /// 跟 ref 同一種段落的每一條
    private func siblings(of ref: NoteItemRef) -> [NoteItemRef] {
        switch ref {
        case .summary: return summary.indices.map { .summary($0) }
        case .decisions: return decisions.indices.map { .decisions($0) }
        case .actionItems: return actionItems.indices.map { .actionItems($0) }
        case .openQuestions: return openQuestions.indices.map { .openQuestions($0) }
        case .topicPoint: return topics.indices.flatMap { t in topics[t].points.indices.map { .topicPoint(t, $0) } }
        case .custom: return custom.indices.flatMap { c in custom[c].items.indices.map { .custom(c, $0) } }
        case .person: return people.indices.flatMap { p in people[p].points.indices.map { .person(p, $0) } }
        }
    }

    /// 原文是 text 的那一條現在在哪：前面刪了一條、復原上一版、重新整理之後位置會變，只認第幾條會動到別條。
    /// 原來的位置對得上就是它，不然找同一段裡最近的；沒有了是 nil。
    /// 給了那時的紀錄（old）時分得出文字一樣的好幾條（兩個人都要「準備簡報」）：負責人、時間點也一樣的才是它，跟別人那一條一樣的不是
    func locate(_ ref: NoteItemRef, text: String, in old: MeetingNotes? = nil) -> NoteItemRef? {
        var same = siblings(of: ref).filter { self.text(at: $0) == text }
        if let old {
            let mine = old.details(at: ref)
            let others = old.siblings(of: ref).filter { $0 != ref && old.text(at: $0) == text }.map { old.details(at: $0) }
            let exact = same.filter { details(at: $0) == mine }
            // 負責人改了名字的：剩下對不上別條的
            same = exact.isEmpty ? same.filter { !others.contains(details(at: $0)) } : exact
        }
        if same.contains(ref) { return ref }
        let from = ref.sortKey
        func distance(_ other: NoteItemRef) -> (Int, Int) { (abs(other.sortKey.1 - from.1), abs(other.sortKey.2 - from.2)) }
        return same.min { distance($0) < distance($1) }
    }

    /// 每一段有幾條、各在什麼時間
    private var layout: [[[String]]] {
        [[summary.map(\.time), decisions.map(\.time), actionItems.map(\.time), openQuestions.map(\.time)],
         topics.map { $0.points.map(\.time) }, custom.map { $0.items.map(\.time) }, people.map { $0.points.map(\.time) }]
    }

    /// 正在就地改的那一條，紀錄從 old 變成這一份之後在哪、原文變成什麼（design §74）；不在了是 nil。
    /// 改說話者的名字、「一起改…」會把每一條的字換掉、條數和時間點都不變：原文找不到、但整份的條數和時間點都一樣時，同一個位置就是它
    func follow(_ ref: NoteItemRef, text: String, from old: MeetingNotes) -> (ref: NoteItemRef, text: String)? {
        if let at = locate(ref, text: text, in: old) { return (at, text) }
        // 沒有時間點的（從文字匯入的會議）分不出是不是同一條
        guard let now = self.text(at: ref), details(at: ref).first?.isEmpty == false, layout == old.layout else { return nil }
        return (ref, now)
    }

    /// 第幾個人的卡片，紀錄從 old 變成這一份之後是第幾張（design §74）；不在了是 nil
    func followPerson(_ index: Int, from old: MeetingNotes) -> Int? {
        guard old.people.indices.contains(index) else { return nil }
        let name = old.people[index].name
        if people.indices.contains(index), people[index].name == name { return index }
        // 找不到這個名字、人數一樣：改了名字
        return people.firstIndex { $0.name == name } ?? (people.count == old.people.count ? index : nil)
    }

    /// 待確認的題目：old 的第幾題現在是第幾題，不在了的沒有（design §31.2）。前一題整理好拿掉、後面的往前移時照題目找；
    /// 改說話者的名字、「一起改…」把題目的字也換了，條數和時間點都沒變時照位置（同 follow）
    func reviewItemsMoved(from old: MeetingNotes) -> [Int: Int] {
        var moved: [Int: Int] = [:]
        func match(_ same: (ReviewItem, ReviewItem) -> Bool) {
            for stays in [true, false] {   // 先看原來的位置，再找別的位置
                for (i, item) in old.reviewItems.enumerated() where moved[i] == nil {
                    moved[i] = reviewItems.indices.first { (!stays || $0 == i) && same(reviewItems[$0], item) && !moved.values.contains($0) }
                }
            }
        }
        // 字和時間點都一樣的先認：同一句問兩次時（「是誰？」）分得出是哪一題；再認只有字一樣的
        match { $0.question == $1.question && $0.time == $1.time }
        match { $0.question == $1.question }
        // 字換了的照位置。沒有時間點的（從文字匯入的會議）分不出是不是同一題
        guard layout == old.layout, reviewItems.count == old.reviewItems.count,
              zip(reviewItems, old.reviewItems).allSatisfy({ $0.time == $1.time && $0.yesNo == $1.yesNo }) else { return moved }
        for (i, item) in old.reviewItems.enumerated() where moved[i] == nil && !item.time.isEmpty && !moved.values.contains(i) { moved[i] = i }
        return moved
    }

    /// 改一條紀錄的文字（時間點不變）
    mutating func setText(_ text: String, at ref: NoteItemRef) {
        guard self.text(at: ref) != nil else { return }
        switch ref {
        case .summary(let i): summary[i].text = text
        case .decisions(let i): decisions[i].text = text
        case .actionItems(let i): actionItems[i].task = text
        case .openQuestions(let i): openQuestions[i].text = text
        case .topicPoint(let t, let p): topics[t].points[p].text = text
        case .custom(let c, let i): custom[c].items[i].text = text
        case .person(let p, let i): people[p].points[i].text = text
        }
    }

    /// 刪掉一條紀錄
    mutating func remove(at ref: NoteItemRef) {
        guard text(at: ref) != nil else { return }
        switch ref {
        case .summary(let i): summary.remove(at: i)
        case .decisions(let i): decisions.remove(at: i)
        case .actionItems(let i): actionItems.remove(at: i)
        case .openQuestions(let i): openQuestions.remove(at: i)
        case .topicPoint(let t, let p): topics[t].points.remove(at: p)
        case .custom(let c, let i): custom[c].items.remove(at: i)
        case .person(let p, let i): people[p].points.remove(at: i)
        }
    }
}

/// 一條紀錄的位置（design §31.1）：待確認的題目對應到哪一條
enum NoteItemRef: Hashable, Codable {
    case summary(Int), decisions(Int), actionItems(Int), openQuestions(Int)
    /// 第幾個議題的第幾個要點
    case topicPoint(Int, Int)
    /// 第幾個自訂段落的第幾條
    case custom(Int, Int)
    /// 每個人的重點：第幾個人的第幾條（design §66）
    case person(Int, Int)

    /// 標準答案用的名稱和排序（design-windows §4：Windows 的 ReviewLinks 跟這裡比對）
    var sectionName: String {
        switch self {
        case .summary: return "summary"
        case .decisions: return "decisions"
        case .actionItems: return "actionItems"
        case .openQuestions: return "openQuestions"
        case .topicPoint: return "topicPoint"
        case .custom: return "custom"
        case .person: return "person"
        }
    }

    /// 播放器記住「正在播放哪一條」用的字串（design §101.2）
    var anchor: String {
        switch self {
        case .summary(let i), .decisions(let i), .actionItems(let i), .openQuestions(let i): return "\(sectionName):\(i)"
        case .topicPoint(let a, let i), .custom(let a, let i), .person(let a, let i): return "\(sectionName):\(a):\(i)"
        }
    }

    /// 在哪一組裡；不分組的是 nil
    var group: NoteGroupRef? {
        switch self {
        case .topicPoint(let t, _): return .topic(t)
        case .custom(let c, _): return .custom(c)
        case .person(let p, _): return .person(p)
        case .summary, .decisions, .actionItems, .openQuestions: return nil
        }
    }

    var sortKey: (Int, Int, Int) {
        switch self {
        case .summary(let i): return (0, i, 0)
        case .decisions(let i): return (1, i, 0)
        case .actionItems(let i): return (2, i, 0)
        case .openQuestions(let i): return (3, i, 0)
        case .topicPoint(let t, let i): return (4, t, i)
        case .custom(let c, let i): return (5, c, i)
        case .person(let p, let i): return (6, p, i)
        }
    }
}

/// 一組一組的條目：第幾個議題、第幾個自訂段落、第幾個人
enum NoteGroupRef: Hashable {
    case topic(Int), custom(Int), person(Int)
}

extension MeetingNotes {
    /// 待確認的題目對應到紀錄的條目（R41.1，design §31.1）：題目和條目的時間點同一秒的全標；
    /// 沒有同一秒的，標時間最接近、差距 10 秒以內的一條。對不到的題目不在結果裡（只在待確認分頁）。
    /// 議題的標題不算條目，只有要點算。載入會議時算一次（`MeetingDetail.reviewLinks`）
    func reviewLinks() -> [NoteItemRef: [Int]] {
        var entries: [(ref: NoteItemRef, seconds: Double)] = []
        func add(_ items: [Item], _ make: (Int) -> NoteItemRef) {
            for (i, item) in items.enumerated() {
                if let seconds = TimeFormat.seconds(item.time) { entries.append((make(i), seconds)) }
            }
        }
        add(summary) { .summary($0) }
        add(decisions) { .decisions($0) }
        for (i, item) in actionItems.enumerated() {
            if let seconds = TimeFormat.seconds(item.time) { entries.append((.actionItems(i), seconds)) }
        }
        add(openQuestions) { .openQuestions($0) }
        for (t, topic) in topics.enumerated() { add(topic.points) { .topicPoint(t, $0) } }
        for (c, section) in custom.enumerated() { add(section.items) { .custom(c, $0) } }
        for (p, person) in people.enumerated() { add(person.points) { .person(p, $0) } }

        var links: [NoteItemRef: [Int]] = [:]
        for (index, item) in reviewItems.enumerated() {
            guard let seconds = TimeFormat.seconds(item.time) else { continue }
            let exact = entries.filter { $0.seconds == seconds }
            if !exact.isEmpty {
                for entry in exact { links[entry.ref, default: []].append(index) }
            } else if let nearest = entries.min(by: { abs($0.seconds - seconds) < abs($1.seconds - seconds) }),
                      abs(nearest.seconds - seconds) <= 10 {
                links[nearest.ref, default: []].append(index)
            }
        }
        return links
    }
}

/// 時間點格式：mm:ss，超過一小時用 h:mm:ss（與逐字稿一致）
enum TimeFormat {
    /// 外面來的時間（匯入的字幕檔、別人給的封包、伺服器、模型）先限在 0～10 億秒，不是有限的數字當 0：
    /// Int() 遇到 inf、NaN、超過範圍的值會當掉，存進資料庫後每次打開、匯出都當
    static func sane(_ seconds: Double) -> Double {
        seconds.isFinite ? min(max(0, seconds), 1e9) : 0
    }

    static func string(_ seconds: Double) -> String {
        // 一般的值結果不變
        let s = Int(sane(seconds))
        if s >= 3600 { return String(format: "%d:%02d:%02d", s / 3600, s % 3600 / 60, s % 60) }
        return String(format: "%02d:%02d", s / 60, s % 60)
    }

    /// 模型偶爾會照抄逐字稿的寫法，把時間寫成「[03:15]」：去掉前後的括號和空白
    static func clean(_ text: String) -> String {
        text.trimmingCharacters(in: CharacterSet(charactersIn: "[]()（）【】").union(.whitespacesAndNewlines))  // l10n-skip
    }

    static func seconds(_ text: String) -> Double? {
        // 「03:15–05:20」這種範圍取開頭；全形冒號也接受
        let first = clean(text).replacingOccurrences(of: "：", with: ":")  // l10n-skip
            .split(whereSeparator: { "–—-~〜～ ".contains($0) }).first.map(String.init) ?? ""  // l10n-skip
        let parts = first.split(separator: ":").map { Int($0) }
        guard !parts.isEmpty, parts.count <= 3, parts.allSatisfy({ $0 != nil }) else { return nil }
        return Double(parts.compactMap { $0 }.reduce(0) { $0 * 60 + $1 })
    }

    /// 會議長度的口語說法，例如「9 分鐘」「1 小時 5 分鐘」；介面用介面語言，匯出用會議語言
    /// language 是 nil 時用介面語言（畫面上），簡體介面轉成簡體（design §48.2）；匯出給會議語言
    static func duration(_ seconds: Int?, language: MeetingLanguage? = nil) -> String {
        guard let seconds else { return "" }
        let l = language ?? .interface
        let minutes = max(1, Int((Double(seconds) / 60).rounded()))
        let h = minutes / 60, m = minutes % 60
        let text: String
        if minutes >= 60 {
            text = m == 0 ? l.format(zh: "%lld 小時", en: "%lld hr", ja: "%lld 時間", h)
            : l.format(zh: "%lld 小時 %lld 分鐘", en: "%lld hr %lld min", ja: "%lld 時間 %lld 分", h, m)
        } else {
            text = l.format(zh: "%lld 分鐘", en: "%lld min", ja: "%lld 分", minutes)
        }
        return language == nil && MeetingLanguage.simplifiedInterface ? ChineseScript.toSimplifiedUI(text) : text
    }

    /// srt 用 00:01:02,345；vtt 用 00:01:02.345
    static func subtitle(_ seconds: Double, separator: String) -> String {
        let ms = Int((sane(seconds) * 1000).rounded())
        return String(format: "%02d:%02d:%02d%@%03d", ms / 3_600_000, ms % 3_600_000 / 60_000, ms % 60_000 / 1000, separator, ms % 1000)
    }
}

enum DateText {
    static let formatter: DateFormatter = {
        let f = DateFormatter()
        f.calendar = Calendar(identifier: .gregorian)
        f.locale = Locale(identifier: "en_US_POSIX")
        f.dateFormat = "yyyy-MM-dd"
        return f
    }()

    static func string(_ date: Date) -> String { formatter.string(from: date) }
    static func date(_ text: String) -> Date? { formatter.date(from: text) }

    /// 星期幾：中文「星期四」、英文「Thursday」
    static func weekday(_ text: String, language: MeetingLanguage = .interface) -> String {
        guard let date = date(text) else { return "" }
        return date.formatted(Date.FormatStyle(locale: language.locale).weekday(.wide))
    }
}
