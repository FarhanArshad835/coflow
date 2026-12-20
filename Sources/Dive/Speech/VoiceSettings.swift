import DiveCore
import SwiftUI

/// The "Voice" setting: OsmoDive's own speech (default), or a speech-to-speech model the owner connects with their own key.
/// Self-contained, so it can move anywhere in the window.
struct VoiceSettings: View {
    @ObservedObject var engine: Engine
    @ObservedObject private var link = VoiceLink.shared
    @State private var draft = VoiceChoice.saved
    @State private var saved = VoiceChoice.saved
    @State private var key = ""
    @State private var message = ""

    /// Read from the keychain only when the provider changes or a key is saved.
    @State private var hasKey = false
    private func checkKey() { hasKey = draft.provider.host.flatMap { KeyStore.read($0) }.map { !$0.isEmpty } ?? false }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Picker(selection: $draft.provider) {
                ForEach(VoiceProvider.allCases, id: \.self) { p in Text(p == .local ? "OsmoDive (default)" : p.title).tag(p) }
            } label: { Text("Voice").font(.headline) }
            Text(VoiceTools.privacyNote(draft.provider))
                .foregroundStyle(draft.provider == .local ? Color.secondary : Color.orange).font(.subheadline)
                .fixedSize(horizontal: false, vertical: true)
            if draft.provider != .local {
                if draft.provider == .elevenlabs {
                    TextField("Agent ID", text: $draft.agent)
                    Text("The agent needs OsmoDive's four client tools. See docs/VOICE.md.").foregroundStyle(.secondary).font(.subheadline)
                } else {
                    TextField("Model (empty: \(draft.provider.defaultModel))", text: $draft.model)
                }
                SecureField(keyLabel, text: $key)
                HStack {
                    if draft != saved || !key.isEmpty { Button("Save") { save() }.buttonStyle(.borderedProminent) }
                    Button(link.live ? "End conversation" : "Start talking") { link.toggle(engine) }
                        .disabled(draft != saved || !key.isEmpty)
                    Spacer()
                }
                Text("Double-tap right Option to start or end it. Holding right Option still uses OsmoDive's own speech.")
                    .foregroundStyle(.secondary).font(.subheadline).fixedSize(horizontal: false, vertical: true)
            } else if draft != saved {
                Button("Save") { save() }.buttonStyle(.borderedProminent)
            }
            if !link.state.isEmpty { Text(link.state).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true) }
            if !message.isEmpty { Text(message).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true) }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .textFieldStyle(.roundedBorder)
        .onChange(of: draft.provider) { _ in key = ""; message = ""; checkKey() }
        .onAppear { checkKey() }
    }

    private var keyLabel: String {
        let base = draft.provider == .elevenlabs ? "ElevenLabs API key (empty for a public agent)" : "\(draft.provider.company) API key"
        return hasKey ? base + ", saved. Empty: keep it" : base
    }

    private func save() {
        do {
            try draft.check()
            if !key.isEmpty, let host = draft.provider.host { try KeyStore.save(key.trimmed, for: host); key = ""; checkKey() }
            if link.live { link.stop("Voice conversation ended: the setting changed.") }
            VoiceChoice.saved = draft; saved = draft
            message = draft.provider == .local ? "OsmoDive's own speech is on." : "Saved. Press Start talking or double-tap right Option."
        } catch { message = error.localizedDescription }
    }
}
