import AppKit
import DiveCore
import Security
import SwiftUI

/// API keys live in the login keychain, one per server.
enum KeyStore {
    private static func query(_ server: String) -> [String: Any] {
        [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: "OsmoDive AI key", kSecAttrAccount as String: server]
    }
    static func read(_ server: String?) -> String? {
        guard let server else { return nil }
        var q = query(server), out: CFTypeRef?
        q[kSecReturnData as String] = true
        guard SecItemCopyMatching(q as CFDictionary, &out) == errSecSuccess, let data = out as? Data else { return nil }
        return String(data: data, encoding: .utf8)
    }
    static func save(_ key: String, for server: String) throws {
        let data = [kSecValueData as String: Data(key.utf8)]
        var status = SecItemUpdate(query(server) as CFDictionary, data as CFDictionary)
        if status == errSecItemNotFound { status = SecItemAdd(query(server).merging(data) { a, _ in a } as CFDictionary, nil) }
        guard status == errSecSuccess else { throw DiveError("The key could not be saved in the keychain.") }
    }
}

extension ModelChoice {
    static var saved: ModelChoice {
        get { UserDefaults.standard.data(forKey: "ai").flatMap { try? JSONDecoder().decode(ModelChoice.self, from: $0) } ?? ModelChoice(.claude) }
        set { UserDefaults.standard.set(try? JSONEncoder().encode(newValue), forKey: "ai") }
    }
}

struct ModelPicker: View {
    @ObservedObject var engine: Engine
    @State private var draft = ModelChoice.saved
    @State private var key = ""
    @State private var found: [String] = []
    @State private var message = ""
    @State private var conn: Connections?
    /// Shown once after the update that moved quick requests to Haiku, to owners on the default.
    @AppStorage("haikuNoticeSeen") private var haikuNoticeSeen = false

    private var serves: Bool { (draft.kind == .local || draft.kind == .api) && !draft.isClaudeKey }

    /// What the owner picks. A Claude API key is an API server underneath, in Anthropic's own format.
    private enum Lane: Hashable { case claude, claudeKey, chatgpt, local, api }
    private var lane: Binding<Lane> {
        Binding(get: {
            if draft.isClaudeKey { return .claudeKey }
            switch draft.kind { case .claude: return .claude; case .chatgpt: return .chatgpt; case .local: return .local; case .api: return .api }
        }, set: pick)
    }

    /// A new choice starts from what is in use, when it is the same kind, else from the first preset.
    private func pick(_ lane: Lane) {
        message = ""; found = []; key = ""
        let now = engine.ai
        switch lane {
        case .claudeKey: draft = now.isClaudeKey ? now : .claudeKey()
        case .api: draft = now.kind == .api && !now.isClaudeKey ? now : ModelChoice(.api, address: ModelChoice.presets.first { $0.kind == .api }?.address ?? "")
        case .claude, .chatgpt, .local:
            let kind: ModelChoice.Kind = lane == .claude ? .claude : lane == .chatgpt ? .chatgpt : .local
            draft = now.kind == kind ? now : ModelChoice(kind, address: ModelChoice.presets.first { $0.kind == kind }?.address ?? "")
        }
    }

    /// The saved name stays in the list even when it is not one of the usual ones.
    private func claudeModels(_ names: [(String, String)], _ current: String) -> [(String, String)] {
        names.contains { $0.0 == current } || current.isEmpty ? names : names + [(current, current)]
    }
    private var presets: [(name: String, kind: ModelChoice.Kind, address: String)] { ModelChoice.presets.filter { $0.kind == draft.kind } }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Picker(selection: lane) {
                Text(name("Claude plan", .claude)).tag(Lane.claude)
                Text("Claude API key (fast)").tag(Lane.claudeKey)
                Text(name("ChatGPT plan (beta)", .chatgpt)).tag(Lane.chatgpt)
                Text(name("Local model (beta)", .local)).tag(Lane.local)
                Text("API key (beta)").tag(Lane.api)
            } label: { Text("AI model").font(.headline) }
            if !haikuNoticeSeen, engine.ai.kind == .claude, engine.ai.model.trimmingCharacters(in: .whitespaces).isEmpty {
                HStack {
                    Text("Quick requests now use Haiku for speed. Change it in AI Model.").frame(maxWidth: .infinity, alignment: .leading).fixedSize(horizontal: false, vertical: true)
                    Button("OK") { haikuNoticeSeen = true }
                }
            }
            if let note = setupNote {
                HStack {
                    Text(note).foregroundStyle(.orange).frame(maxWidth: .infinity, alignment: .leading).fixedSize(horizontal: false, vertical: true)
                    if let script = Connections.setupScript(draft.kind) { Button("Set up") { setUp(script) } }
                }
            }
            if draft.kind == .chatgpt {
                HStack {
                    TextField("Model (empty: Codex default)", text: $draft.model)
                    models
                }
                TextField("Stronger model for hard requests (optional)", text: $draft.strong)
            }
            if draft.kind == .claude {
                Picker("Quick model", selection: $draft.model) {
                    ForEach(claudeModels([("", "Haiku 5.5 (fastest)"), ("claude-sonnet-5-5", "Sonnet 5.5")], draft.model), id: \.0) { Text($0.1).tag($0.0) }
                }
            }
            if draft.isClaudeKey {
                Picker("Model", selection: $draft.model) {
                    ForEach(claudeModels([("claude-haiku-5-5", "Haiku 5.5 (fastest)"), ("claude-sonnet-5-5", "Sonnet 5.5")], draft.model), id: \.0) { Text($0.1).tag($0.0) }
                }
                Picker("Hard requests", selection: $draft.strong) {
                    ForEach(claudeModels([("claude-opus-5-5", "Opus 5.5"), ("claude-sonnet-5-5", "Sonnet 5.5")], draft.strong), id: \.0) { Text($0.1).tag($0.0) }
                }
                SecureField("Anthropic API key (empty: keep the saved one)", text: $key)
                Text("Talks to Anthropic directly and is billed per token to your Anthropic account, not your Claude plan. Keeps a cache warm: one small cache write when OsmoDive starts or you switch to it. After that only your requests cost.")
                    .foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            if serves {
                HStack {
                    TextField("Server address", text: $draft.address)
                    Menu("Servers") { ForEach(presets, id: \.name) { p in Button(p.name) { draft.address = p.address } } }.fixedSize()
                }
                HStack {
                    TextField("Model", text: $draft.model)
                    models
                }
                TextField("Stronger model for hard requests (optional)", text: $draft.strong)
                if draft.kind == .api { SecureField("API key (empty: keep the saved one)", text: $key) }
            }
            if draft != engine.ai || !key.isEmpty { Button("Use this AI") { use() }.buttonStyle(.borderedProminent) }
            if !message.isEmpty { Text(message).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true) }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .textFieldStyle(.roundedBorder)
        // A key typed for one server must not go to another.
        .onChange(of: draft.address) { _ in key = ""; found = [] }
        // First run can switch the AI by itself. Show what is in use.
        .onChange(of: engine.ai) { now in draft = now }
        // Checks what is set up on this Mac. While the chosen AI is not ready, it checks again every 3 seconds for up to 10 minutes.
        .task(id: draft.kind) {
            var before = conn?.state(draft.kind)
            for _ in 0..<200 {
                let c = await Connections.detect()
                if Task.isCancelled { return }
                conn = c
                let now = c.state(draft.kind)
                if now == nil || now == .ready { return arrive(c, setUpNow: before != nil && before != .ready) }
                before = now
                try? await Task.sleep(nanoseconds: 3_000_000_000)
            }
        }
    }

    private func name(_ title: String, _ kind: ModelChoice.Kind) -> String {
        switch conn?.state(kind) {
        case .ready?: title + " · ready"
        case .signedOut?: title + " · not signed in"
        case .missing?: title + (kind == .local ? " · none running" : " · not set up")
        case nil: title
        }
    }

    private var setupNote: String? {
        switch (draft.kind, conn?.state(draft.kind)) {
        case (.claude, .missing?): "Claude Code is not on this Mac. Set up installs it and signs you in."
        case (.claude, .signedOut?): "Claude Code is not signed in. Set up signs you in."
        case (.chatgpt, .missing?): "Codex is not on this Mac. Set up installs it and signs you in with ChatGPT."
        case (.chatgpt, .signedOut?): "Codex is not signed in with ChatGPT. Set up signs you in."
        case (.local, .missing?): "No Ollama or LM Studio is running on this Mac. Start one and OsmoDive finds it."
        default: nil
        }
    }

    /// Opens the setup in Terminal, so the owner sees every command and signs in there.
    private func setUp(_ script: String) {
        let file = FileManager.default.temporaryDirectory.appendingPathComponent("OsmoDive setup \(draft.kind.rawValue).command")
        do {
            try script.write(to: file, atomically: true, encoding: .utf8)
            try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: file.path)
            NSWorkspace.shared.open(file)
            message = "Finish the steps in Terminal. OsmoDive switches over when you are signed in."
        } catch { message = "Setup could not start: \(error.localizedDescription)" }
    }

    /// The chosen AI is ready. Fill in what is known, and switch to it when the owner just set it up.
    private func arrive(_ c: Connections, setUpNow: Bool) {
        if draft.kind == .local, let found = c.local, draft.model.isEmpty { draft.address = found.address; draft.model = found.model }
        if draft.kind == .chatgpt, found.isEmpty { load() }
        if setUpNow, draft != engine.ai { use(); if message.isEmpty { message = "Connected. OsmoDive now uses this AI." } }
    }

    /// The models the chosen plan or server offers. Pick one for normal requests, or set it as the stronger one.
    private var models: some View {
        Menu("Models") {
            if found.isEmpty { Button("Load list") { load() } }
            ForEach(found, id: \.self) { m in
                Menu(m) {
                    Button("Use for requests") { draft.model = m }
                    Button("Use for hard requests") { draft.strong = m }
                }
            }
        }.fixedSize()
    }

    /// A typed key is saved for the typed server only.
    private func keep() throws {
        guard draft.kind == .api, !key.isEmpty else { return }
        _ = try draft.server()
        guard let name = draft.keyName else { return }
        try KeyStore.save(key.trimmed, for: name); key = ""
    }

    private func load() {
        if draft.kind == .chatgpt {
            message = "Loading models"
            Task {
                do { found = try await CodexSession.models(); message = found.isEmpty ? "No models found." : "\(found.count) models on your ChatGPT plan. Open the menu again." }
                catch { message = error.localizedDescription }
            }
            return
        }
        do {
            try keep()
            let server = try draft.server(), key = draft.kind == .api ? KeyStore.read(draft.keyName) : nil
            message = "Loading models"
            Task {
                do { found = try await ServerSession.models(server, key: key); message = found.isEmpty ? "No models found." : "\(found.count) models. Open the menu again." }
                catch { message = error.localizedDescription }
            }
        } catch { message = error.localizedDescription }
    }

    private func use() {
        do { try keep(); try engine.use(draft); message = "" } catch { message = error.localizedDescription }
    }
}
