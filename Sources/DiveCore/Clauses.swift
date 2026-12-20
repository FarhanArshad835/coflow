import Foundation

/// One spoken request split into the commands in it, such as "open Mail, reply to Anna, then open Notes".
/// Instant mode starts each command once it is closed, while the owner keeps talking.
/// Simultaneous mode runs the commands that do not need each other at the same time.
public enum Clauses {
    /// How a command is joined to the one before it.
    public enum Joiner: Equatable, Sendable { case start, and, comma, sentence, then, also, correction }
    /// What closed a command, so no later word can change it.
    public enum Closer: Equatable, Sendable { case words, pause }

    public struct Clause: Equatable, Sendable {
        /// The words as said, without the joining words before them.
        public let text: String
        public let key: String
        public let joiner: Joiner
        /// Nil while more words can still belong to it.
        public let closer: Closer?
        /// The first command word, such as "open" or "send".
        public let verb: String?
        /// Words for a message or a field follow, such as "say I'll be late".
        public let dictates: Bool
        /// Character offset of the text in what was said.
        public let at: Int
        public var closed: Bool { closer != nil }
        /// "Actually, Notes" or "no, the other one" changes what came before.
        public var corrects: Bool { joiner == .correction || OpenTalk.corrects(text) || OpenTalk.kind(text) == .stop }
    }

    // MARK: words

    /// Words that start a command.
    static let verbs: Set<String> = ["open", "launch", "start", "quit", "close", "reply", "respond", "send", "message", "text", "email", "call", "facetime",
                                     "search", "find", "look", "google", "play", "pause", "resume", "skip", "set", "turn", "switch", "go", "click", "press",
                                     "scroll", "type", "write", "make", "create", "add", "remind", "schedule", "book", "check", "show", "read", "copy", "paste",
                                     "save", "download", "delete", "remove", "move", "rename", "share", "mute", "unmute", "take", "put", "select", "minimize",
                                     "maximize", "hide", "mark", "archive", "forward", "print", "undo", "tell", "say", "ask", "note", "bring", "pull", "zoom", "empty"]
    /// Verbs that clearly start a new command even right after dictated words. "Say thanks, then call me back" is still the message.
    static let strong: Set<String> = ["open", "launch", "quit", "search", "google", "set", "turn", "switch", "remind", "schedule"]
    /// What follows these is a name, a label or search words, which often have "and" in them: "click Save and Close".
    static let named: Set<String> = ["search", "find", "look", "google", "play", "click", "press", "select", "choose", "tap"]
    /// After those, "and" starts a new command only with one of these: "play some jazz and set a timer".
    static let apps: Set<String> = ["open", "launch", "set", "start", "turn", "remind", "schedule", "send", "text", "message", "email"]
    /// "Also" after a message is a clearer sign of a new task than "then": "text Anna I'm late and also start a timer".
    static let alsoAfterMessage: Set<String> = strong.union(["start", "play", "check", "send", "email", "message", "text"])
    /// After "and" these are part of the same job: "open Notes and type hello", "reply to Anna and say I'll be late".
    static let content: Set<String> = ["say", "type", "write", "tell", "ask", "add", "put", "mention", "paste", "click", "press", "select", "scroll", "read", "copy", "save"]
    /// Words after these are a message or field text, not commands.
    static let dictation: Set<String> = ["say", "saying", "says", "type", "typing", "write", "writing", "tell", "telling", "ask", "asking", "called", "named", "titled"]
    /// With these, "that" or "to" starts the message: "reply to Anna that I'm late", "remind me to call Mom and buy milk".
    static let messages: Set<String> = ["reply", "respond", "message", "text", "email", "send", "tell", "let", "write", "remind", "note", "answer", "ask"]
    private static let fillers: Set<String> = ["please", "also", "just", "now", "quickly", "kindly", "ok", "okay", "so", "lets", "let's", "hey", "hi", "um", "uh", "oh", "and", "well", "alright"]
    private static let asks: [[String]] = [["can", "you"], ["could", "you"], ["would", "you"], ["you", "can"], ["i", "want", "you", "to"], ["go", "ahead", "and"]]
    private static let thens: [[String]] = [["and", "after", "that"], ["and", "then"], ["and", "next"], ["and", "afterwards"], ["after", "that"], ["then"], ["next"], ["afterwards"]]
    private static let alsos: [[String]] = [["and", "at", "the", "same", "time"], ["at", "the", "same", "time"], ["and", "meanwhile"], ["and", "also"], ["meanwhile"], ["also"], ["plus"]]
    /// Corrections that need no comma before them.
    private static let fixes: [[String]] = [["no", "wait"], ["no", "no"], ["no", "sorry"], ["scratch", "that"], ["i", "mean"], ["i", "meant"], ["actually"]]
    /// Corrections that need a comma or full stop before them, since "no" and "wait" are ordinary words too.
    private static let fixesAfterStop: Set<String> = ["no", "not", "nope", "stop", "cancel", "instead", "wait", "sorry", "rather"]
    /// A pause ends a command with these. A search or a message can go on after a breath, and opening is done by `Live`.
    static let pauseEnds: Set<String> = ["close", "quit", "switch", "go", "turn", "mute", "unmute", "pause", "resume", "skip", "scroll", "minimize", "maximize", "hide", "save", "undo", "copy", "paste"]
    /// Done with no more words.
    private static let bare: Set<String> = ["undo", "save", "pause", "resume", "skip", "mute", "unmute", "paste", "copy"]

    private struct Word { let key: String, raw: Range<String.Index>, gap: String }

    private static func words(_ text: String) -> [Word] {
        let pattern = try! NSRegularExpression(pattern: #"[\p{L}\p{N}]+(?:['’][\p{L}]+)*"#)
        let ns = text as NSString
        let found = pattern.matches(in: text, range: NSRange(location: 0, length: ns.length)).compactMap { Range($0.range, in: text) }
        return found.enumerated().map { i, r in
            let gap = i == 0 ? String(text[text.startIndex..<r.lowerBound]) : String(text[found[i - 1].upperBound..<r.lowerBound])
            return Word(key: text[r].lowercased().replacingOccurrences(of: "’", with: "'"), raw: r, gap: gap.trimmingCharacters(in: .whitespaces))
        }
    }

    private static func starts(_ w: [Word], _ i: Int, _ seq: [String]) -> Bool {
        i + seq.count <= w.count && zip(w[i..<(i + seq.count)], seq).allSatisfy { $0.key == $1 }
    }

    /// Skips "please", "can you" and the like. Returns where the command word is, if one is there.
    private static func command(_ w: [Word], _ i: Int) -> Int? {
        var i = i
        while i < w.count {
            if fillers.contains(w[i].key) { i += 1; continue }
            if let a = asks.first(where: { starts(w, i, $0) }) { i += a.count; continue }
            break
        }
        return i < w.count && verbs.contains(w[i].key) ? i : nil
    }

    // MARK: splitting

    /// `paused`: the owner stopped talking for a moment, which can close the last command too.
    public static func split(_ text: String, paused: Bool = false) -> [Clause] {
        let w = words(text)
        guard !w.isEmpty else { return [] }
        var out: [Clause] = []
        var from = 0, joiner = Joiner.start, verb: String? = command(w, 0).map { w[$0].key }, dictates = false
        func close(_ end: Int, _ closer: Closer?) {
            guard end > from else { return }
            let s = String(text[w[from].raw.lowerBound..<w[end - 1].raw.upperBound])
            out.append(Clause(text: s, key: OpenTalk.key(s), joiner: joiner, closer: closer, verb: verb, dictates: dictates,
                              at: text.distance(from: text.startIndex, to: w[from].raw.lowerBound)))
        }
        var i = 0
        while i < w.count {
            if i > from, let (next, kind, skip) = boundary(w, i, from: from, verb: verb, dictates: dictates, paused: paused) {
                close(i, .words)
                from = i + skip; joiner = kind; i = from
                verb = kind == .correction ? nil : w[next].key
                dictates = false
                continue
            }
            let k = w[i].key
            if !dictates {
                if dictation.contains(k) { dictates = true }
                else if k == "that", let v = verb, messages.contains(v) { dictates = true }
                else if k == "to", let v = verb, v == "remind" || v == "note" { dictates = true }
                else if i > from, w[i].gap.contains(where: { "\"“:".contains($0) }) { dictates = true }
            }
            i += 1
        }
        // The last command is closed only by a pause, and only when nothing more can belong to it.
        let last = w.count - 1
        let ends = paused && !dictates && verb.map(pauseEnds.contains) == true && OpenTalk.pause(after: w[last].key) < 1
            && (last > from || bare.contains(w[last].key))
        close(w.count, ends ? .pause : nil)
        return out
    }

    /// Whether a new command starts at word `i`. Returns the command word, the kind of join, and how many joining words to skip.
    private static func boundary(_ w: [Word], _ i: Int, from: Int, verb: String?, dictates: Bool, paused: Bool) -> (Int, Joiner, Int)? {
        let gap = w[i].gap
        let stop = gap.contains(where: { ".;!?…".contains($0) }), comma = gap.contains(",") || gap.contains("—")
        // "Open Mail, no, Notes" and "open Mail actually Notes".
        if !dictates || stop || comma {
            if let f = fixes.first(where: { starts(w, i, $0) }), !dictates || f.count > 1 { return (i, .correction, 0) }
            if (stop || comma), fixesAfterStop.contains(w[i].key), !dictates { return (i, .correction, 0) }
        }
        for (list, kind) in [(thens, Joiner.then), (alsos, Joiner.also)] {
            let need = !dictates ? verbs : kind == .also ? alsoAfterMessage : strong
            if let c = list.first(where: { starts(w, i, $0) }), let v = command(w, i + c.count), need.contains(w[v].key) { return (v, kind, v - i) }
        }
        let need = dictates ? strong : verbs
        // Only after a command word: "hey, open Mail" is one command.
        guard verb != nil, let own = command(w, from), own < i else { return nil }
        // "And" needs a whole command on both sides: "open Mail and reply to Anna", never "find and open it".
        if w[i].key == "and", !dictates, i - own >= 2, let v = command(w, i + 1), !content.contains(w[v].key), !named.contains(verb ?? "") || apps.contains(w[v].key),
           v + 1 < w.count || bare.contains(w[v].key) { return (v, .and, v - i) }
        if stop, let v = command(w, i), need.contains(w[v].key) { return (v, .sentence, v - i) }
        if comma, !dictates, let v = command(w, i), !content.contains(w[v].key) { return (v, .comma, v - i) }
        return nil
    }

    // MARK: what may start early

    /// A closed command that can start while the owner is still talking. Dictated words wait for a clear end, never a pause.
    public static func early(_ c: Clause) -> Bool {
        guard c.closed, c.verb != nil, !c.corrects, OpenTalk.kind(c.text) == .request else { return false }
        return !(c.dictates && c.closer == .pause)
    }

    /// A step that waits for the end of talk in instant mode: anything Safety would ask about or refuse,
    /// and keys or text that can send, submit or delete.
    public static func waits(_ step: Step, _ verdict: Verdict) -> Bool {
        if verdict != .allow { return true }
        switch step {
        case .key(let keys): return keys.contains { ["return", "delete", "forwarddelete"].contains($0) }
        case .type(_, let text): return text.contains(where: \.isNewline)
        default: return false
        }
    }

    /// Follows the words while the owner talks and says which commands can start now, in order.
    public struct Tracker: Sendable {
        /// Keys of the commands already started or handled, in order.
        public private(set) var started: [String] = []
        /// A correction or "stop" was heard, or the words changed under a started command. Nothing more starts.
        public private(set) var held = false
        private var last: [String] = []
        public init() {}

        /// The closed commands that are new and the same as in the words before, so a misheard word is not acted on.
        public mutating func feed(_ text: String, paused: Bool) -> [Clause] {
            let all = Clauses.split(text, paused: paused)
            let closed = all.filter(\.closed), keys = closed.map(\.key)
            defer { last = keys }
            if all.contains(where: \.corrects) { held = true }
            if !keys.starts(with: started) { held = true }
            guard !held else { return [] }
            var ready: [Clause] = []
            for (n, c) in closed.enumerated().dropFirst(started.count) {
                let stable = c.closer == .pause || (last.count > n && last[n] == c.key)
                guard stable, early(c) else { break }
                ready.append(c)
            }
            return ready
        }
        public mutating func start(_ c: Clause) { started.append(c.key) }
    }

    // MARK: several tasks in one request

    private static let pointers: Set<String> = ["it", "its", "that", "this", "them", "they", "those", "these", "there", "here", "him", "her", "his", "same", "result", "results", "one", "ones"]
    /// Ends that the next command builds on: it works in the app or on the thing this one found.
    private static let setup: Set<String> = ["open", "launch", "go", "switch", "select", "copy", "click", "press", "find", "look", "bring", "pull"]
    /// Commands that stand alone.
    private static let alone: Set<String> = ["send", "message", "text", "email", "call", "facetime", "set", "start", "remind", "schedule", "play", "pause",
                                             "resume", "mute", "unmute", "turn", "check", "search", "google", "book", "create", "make", "add", "note", "reply"]

    /// Separate tasks in one request that can run at the same time, as their own words. Nil when the request is one task or the parts depend on each other.
    public static func tasks(_ text: String) -> [String]? {
        let cs = split(text, paused: true)
        guard cs.count > 1, cs.allSatisfy({ $0.verb != nil && !$0.corrects }) else { return nil }
        var groups: [[Clause]] = [[cs[0]]]
        for c in cs.dropFirst() {
            let before = groups[groups.count - 1].last!
            let words = Set(c.key.split(separator: " ").map(String.init))
            let free = words.isDisjoint(with: pointers) && !setup.contains(before.verb ?? "") && c.joiner != .then
            let separate = free && (c.joiner == .also || (alone.contains(c.verb ?? "") && alone.contains(before.verb ?? "")))
            if separate { groups.append([c]) } else { groups[groups.count - 1].append(c) }
        }
        guard groups.count > 1 else { return nil }
        // A group keeps the words between its first and last command as said.
        return groups.map { g in
            let a = text.index(text.startIndex, offsetBy: g[0].at), last = g[g.count - 1]
            let b = text.index(text.startIndex, offsetBy: last.at + last.text.count)
            return String(text[a..<b])
        }
    }

    /// The words from command `n` to the end, as said.
    public static func rest(_ text: String, from c: Clause) -> String {
        String(text[text.index(text.startIndex, offsetBy: min(c.at, text.count))...]).trimmingCharacters(in: .whitespaces)
    }
}
