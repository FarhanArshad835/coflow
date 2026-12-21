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

/// What the owner is filling in on the AI Model page, kept while other pages show.
@MainActor final class PickerForm: ObservableObject {
    @Published var draft: ModelChoice
    @Published var key = ""
    @Published var found = ModelList()
    @Published var message = ""
    @Published var conn: Connections?
    /// The last key test, and whether one is running.
    @Published var check: KeyCheck?
    @Published var checking = false
    /// "Copied" shows on the setup prompt button for a moment.
    @Published var copied = false
    let live: Bool
    init(draft: ModelChoice, connections: Connections? = nil) { self.draft = draft; conn = connections; live = connections == nil }
}

struct ModelPicker<M: DiveModel>: View {
    @ObservedObject var engine: M
    /// Owned by the window, so an unsaved address, model or key survives a switch to another page.
    @ObservedObject var form: PickerForm
    private var draft: ModelChoice { get { form.draft } nonmutating set { form.draft = newValue } }
    private var key: String { get { form.key } nonmutating set { form.key = newValue } }
    private var found: ModelList { get { form.found } nonmutating set { form.found = newValue } }
    private var message: String { get { form.message } nonmutating set { form.message = newValue } }
    private var conn: Connections? { get { form.conn } nonmutating set { form.conn = newValue } }
    /// False in --render-ui pictures: show the given connections and check nothing.
    private var live: Bool { form.live }

    private var serves: Bool { draft.kind == .local || draft.kind == .api }
    private var presets: [(name: String, kind: ModelChoice.Kind, address: String)] { ModelChoice.presets.filter { $0.kind == draft.kind } }

    private struct Provider { let kind: ModelChoice.Kind, title: String, detail: String, symbol: String, tint: Color, beta: Bool }
    private let providers = [
        Provider(kind: .claude, title: "Claude plan", detail: "Uses your Claude Code login", symbol: "sparkle", tint: Color(red: 0.85, green: 0.47, blue: 0.34), beta: false),
        Provider(kind: .chatgpt, title: "ChatGPT plan", detail: "Uses your Codex login", symbol: "bubble.left.fill", tint: Color(red: 0.06, green: 0.64, blue: 0.5), beta: true),
        Provider(kind: .local, title: "Local model", detail: "Ollama or LM Studio on this Mac", symbol: "desktopcomputer", tint: .gray, beta: true),
        Provider(kind: .api, title: "API key", detail: "OpenAI, OpenRouter, Gemini or another server", symbol: "key.fill", tint: .purple, beta: true),
    ]

    var body: some View {
        VStack(alignment: .leading, spacing: Space.xl) {
            SettingsSection("Provider") {
                ForEach(Array(providers.enumerated()), id: \.element.kind) { n, p in
                    if n > 0 { RowDivider() }
                    providerRow(p)
                }
            }
            if let note = setupNote {
                Notice(text: note, button: Connections.setupScript(draft.kind) == nil ? nil : "Set Up") {
                    if let script = Connections.setupScript(draft.kind) { setUp(script) }
                }
            }
            SettingsSection {
                SettingRow("Set up another AI", symbol: "doc.on.clipboard", tint: .blue, detail: "Copy a prompt for Claude Code, Codex or any AI. It walks you through.") {
                    Button(form.copied ? "Copied" : "Copy Setup Prompt") { copyPrompt() }.controlSize(.small)
                        .accessibilityHint("Copies a setup prompt to paste into your own AI")
                }
            }
            if draft.kind == .chatgpt {
                SettingsSection("Model") {
                    field("Model") { TextField("Model", text: $form.draft.model, prompt: Text("Codex default")); models }
                    if !found.main.isEmpty {
                        RowDivider()
                        field("Recommended") { chips(found.main) }
                    }
                    if !found.other.isEmpty {
                        RowDivider()
                        field("Other models") {
                            VStack(alignment: .leading, spacing: 6) {
                                chips(found.other)
                                Text("They work, but may be slower.").font(.rowDetail).foregroundStyle(.secondary)
                            }
                        }
                    }
                    RowDivider()
                    field("Hard requests") { TextField("Stronger model", text: $form.draft.strong, prompt: Text("Optional stronger model")) }
                }
                if let slow = found.note(for: draft.model) ?? found.note(for: draft.strong) {
                    Label(slow, systemImage: "tortoise.fill").font(.rowDetail).foregroundStyle(.orange).padding(.leading, Space.xs)
                }
            }
            if serves {
                SettingsSection("Server", footer: draft.kind == .api ? "The key is kept in your login keychain, saved for this server only." : nil) {
                    field("Address") {
                        TextField("Server address", text: $form.draft.address, prompt: Text("https://…"))
                        Menu { ForEach(presets, id: \.name) { p in Button(p.name) { draft.address = p.address } } } label: { Text("Presets") }
                            .fixedSize().accessibilityLabel("Server presets")
                    }
                    RowDivider()
                    field("Model") { TextField("Model", text: $form.draft.model, prompt: Text("Model name")); models }
                    RowDivider()
                    field("Hard requests") { TextField("Stronger model", text: $form.draft.strong, prompt: Text("Optional stronger model")) }
                    if draft.kind == .api {
                        RowDivider()
                        field("API key") {
                            SecureField("API key", text: $form.key, prompt: Text("Empty keeps the saved key"))
                            Button("Paste") { paste() }.fixedSize().accessibilityHint("Fills the key from the clipboard")
                            Button("Test") { test() }.fixedSize().disabled(form.checking).accessibilityHint("Checks the key with a free call")
                        }
                        keyStatus
                    }
                }
            }
            HStack(spacing: Space.m) {
                if !message.isEmpty {
                    Text(message).font(.rowDetail).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                }
                Spacer(minLength: 0)
                if draft != engine.ai || !key.isEmpty {
                    Button("Use This AI") { use() }.buttonStyle(.borderedProminent).tint(.dive).controlSize(.large)
                } else {
                    Label("In use", systemImage: "checkmark.circle.fill").font(.rowTitle).foregroundStyle(.green)
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .textFieldStyle(.roundedBorder)
        // A key typed for one server must not go to another.
        .onChange(of: draft.address) { _ in key = ""; found = ModelList(); form.check = nil }
        .onChange(of: form.key) { _ in form.check = nil }
        .onChange(of: draft.kind) { kind in
            message = ""; found = ModelList(); key = ""; form.check = nil
            draft = kind == engine.ai.kind ? engine.ai : ModelChoice(kind, address: ModelChoice.presets.first { $0.kind == kind }?.address ?? "")
        }
        // Checks what is set up on this Mac. While the chosen AI is not ready, it checks again every 3 seconds for up to 10 minutes.
        .task(id: draft.kind) {
            guard live else { return }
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

    private func providerRow(_ p: Provider) -> some View {
        let chosen = draft.kind == p.kind
        return Button { draft.kind = p.kind } label: {
            SettingRow(p.title, symbol: p.symbol, tint: p.tint, detail: p.detail, badge: p.beta ? "Beta" : nil) {
                HStack(spacing: Space.s) {
                    if let s = conn?.state(p.kind) { StateLabel(state: s, local: p.kind == .local) }
                    Image(systemName: chosen ? "checkmark.circle.fill" : "circle")
                        .font(.system(size: 16)).foregroundStyle(chosen ? Color.dive : Color.secondary.opacity(0.5))
                }
            }
            .contentShape(Rectangle())
            .background(chosen ? Color.dive.opacity(0.07) : .clear)
        }
        .buttonStyle(.plain)
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(chosen ? [.isButton, .isSelected] : .isButton)
    }

    /// A labelled line inside a group, with the field and its menu.
    private func field<Content: View>(_ label: String, @ViewBuilder _ content: () -> Content) -> some View {
        HStack(spacing: Space.m) {
            Text(label).font(.rowTitle).frame(width: 104, alignment: .leading)
            content()
        }
        .padding(.horizontal, Space.m).padding(.vertical, 9)
    }

    /// Ready, not signed in, or not set up, as a small coloured line.
    private struct StateLabel: View {
        let state: Connections.State, local: Bool
        var body: some View {
            let (text, color): (String, Color) = switch state {
            case .ready: ("Ready", .green)
            case .signedOut: ("Not signed in", .orange)
            case .missing: (local ? "None running" : "Not set up", .secondary)
            }
            HStack(spacing: 4) {
                Circle().fill(color).frame(width: 6, height: 6)
                Text(text).font(.system(size: 11, weight: .medium)).foregroundStyle(.secondary)
            }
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
        Menu {
            if found.isEmpty { Button("Load list") { load() } }
            if found.other.isEmpty {
                ForEach(found.main, id: \.self) { item($0) }
            } else {
                Section("Recommended") { ForEach(found.main, id: \.self) { item($0) } }
                Section("Other models, may be slower") { ForEach(found.other, id: \.self) { item($0) } }
            }
        } label: { Text("Models") }.fixedSize().accessibilityLabel("Load or pick a model")
    }

    private func item(_ m: String) -> some View {
        Menu(m) {
            Button("Use for requests") { draft.model = m }
            Button("Use for hard requests") { draft.strong = m }
        }
    }

    /// Each model as a button. A click picks it for requests; the right-click menu sets it for hard requests.
    private func chips(_ names: [String]) -> some View {
        Flow(spacing: 6) {
            ForEach(names, id: \.self) { m in
                let chosen = draft.model == m
                Button { draft.model = m } label: {
                    Text(m).font(.system(size: 12, weight: .medium))
                        .padding(.horizontal, 9).padding(.vertical, 4)
                        .foregroundStyle(chosen ? Color.white : Color.primary)
                        .background(chosen ? AnyShapeStyle(Color.dive) : AnyShapeStyle(Color.primary.opacity(0.08)), in: Capsule())
                        .contentShape(Capsule())
                }
                .buttonStyle(.plain)
                .contextMenu { Button("Use for hard requests") { draft.strong = m } }
                .accessibilityAddTraits(chosen ? [.isButton, .isSelected] : .isButton)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    /// Under the key: the test result on the left, and the provider's key page on the right.
    private var keyStatus: some View {
        HStack(spacing: Space.s) {
            if form.checking {
                ProgressView().controlSize(.small)
                Text("Testing the key").font(.rowDetail).foregroundStyle(.secondary)
            } else if let c = form.check {
                Image(systemName: c.ok ? "checkmark.circle.fill" : "exclamationmark.triangle.fill").foregroundStyle(c.ok ? Color.green : Color.orange)
                Text(c.line).font(.rowDetail).foregroundStyle(c.ok ? Color.primary : Color.secondary).fixedSize(horizontal: false, vertical: true)
            } else {
                Text("Copy your key, then press Paste and Test.").font(.rowDetail).foregroundStyle(.secondary)
            }
            Spacer(minLength: 0)
            if let p = KeyHelp.provider(for: try? draft.server()) {
                Button("Get a Key") { NSWorkspace.shared.open(p.page) }.controlSize(.small)
                    .help("Opens the \(p.name) page where you make a key")
            }
        }
        .padding(.leading, 104 + Space.m * 2).padding(.trailing, Space.m).padding(.bottom, 10)
        .accessibilityElement(children: .contain)
    }

    /// Fills the key from the clipboard when it looks like a key for this server. The clipboard text is never shown.
    private func paste() {
        let server = try? draft.server()
        if let k = KeyHelp.key(in: NSPasteboard.general.string(forType: .string) ?? "", for: server) {
            key = k
            form.check = KeyCheck(ok: true, line: "Key pasted. Press Test to check it.")
        } else {
            let name = KeyHelp.provider(for: server)?.name ?? "API"
            let article = "AEIOU".contains(name.prefix(1)) ? "an" : "a"
            form.check = KeyCheck(ok: false, line: "The clipboard has no \(article) \(name) key. Copy it, then press Paste.")
        }
    }

    /// Checks the typed key, or the saved one, without spending anything.
    private func test() {
        guard let server = try? draft.server() else { form.check = KeyCheck(ok: false, line: "Fix the address first."); return }
        let k = key.trimmed.isEmpty ? (live ? KeyStore.read(draft.keyName) : nil) : key.trimmed
        form.checking = true; form.check = nil
        Task {
            let result = await ServerSession.check(server, key: k, model: draft.model)
            form.check = result; form.checking = false
        }
    }

    private func copyPrompt() {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(SetupPrompt.text, forType: .string)
        form.copied = true
        Task { try? await Task.sleep(nanoseconds: 2_000_000_000); form.copied = false }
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
                do { found = try await CodexSession.allModels(); message = found.isEmpty ? "No models found." : "\(found.count) models on your ChatGPT plan." }
                catch { message = error.localizedDescription }
            }
            return
        }
        do {
            try keep()
            let server = try draft.server(), key = draft.kind == .api ? KeyStore.read(draft.keyName) : nil
            message = "Loading models"
            Task {
                do { found = ModelList(main: try await ServerSession.models(server, key: key)); message = found.isEmpty ? "No models found." : "\(found.count) models. Open the menu again." }
                catch { message = error.localizedDescription }
            }
        } catch { message = error.localizedDescription }
    }

    private func use() {
        do { try keep(); try engine.use(draft); message = "" } catch { message = error.localizedDescription }
    }
}
