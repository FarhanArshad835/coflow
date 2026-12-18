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

    private var serves: Bool { draft.kind == .local || draft.kind == .api }
    private var presets: [(name: String, kind: ModelChoice.Kind, address: String)] { ModelChoice.presets.filter { $0.kind == draft.kind } }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Picker(selection: $draft.kind) {
                Text("Claude plan").tag(ModelChoice.Kind.claude)
                Text("ChatGPT plan (beta)").tag(ModelChoice.Kind.chatgpt)
                Text("Local model (beta)").tag(ModelChoice.Kind.local)
                Text("API key (beta)").tag(ModelChoice.Kind.api)
            } label: { Text("AI model").font(.headline) }
            if draft.kind == .chatgpt {
                HStack {
                    TextField("Model (empty: Codex default)", text: $draft.model)
                    models
                }
                TextField("Stronger model for hard requests (optional)", text: $draft.strong)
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
        .onChange(of: draft.kind) { kind in
            message = ""; found = []; key = ""
            draft = kind == engine.ai.kind ? engine.ai : ModelChoice(kind, address: ModelChoice.presets.first { $0.kind == kind }?.address ?? "")
        }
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
