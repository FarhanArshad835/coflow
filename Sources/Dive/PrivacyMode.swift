import DiveCore
import SwiftUI

/// Private mode for the Mac app: the stored answer, and what changes when it does.
/// Support/install may already have asked. Otherwise the Home page asks once, and nothing is sent until then.
@MainActor final class PrivacyMode: ObservableObject {
    static let shared = PrivacyMode()

    @Published private(set) var choice = Privacy.current
    /// Usage data and update checks may run. Their own switches still apply.
    var sharing: Bool { Privacy.allowsSharing(choice) }
    /// The switch: on for private and for not chosen yet.
    var isPrivate: Bool { !sharing }

    func set(private on: Bool) {
        UserDefaults.standard.set(on, forKey: Privacy.key)
        choice = Privacy.current
        Usage.refresh()
        Updater.shared.check()
    }
}

/// The question on the first launch, unless Support/install already asked. Private is the first button.
struct PrivacyQuestion: View {
    @ObservedObject private var privacy = PrivacyMode.shared
    var body: some View {
        if privacy.choice == .undecided {
            VStack(alignment: .leading, spacing: Space.s) {
                Label(Privacy.question, systemImage: "lock.shield.fill").font(.system(size: 14, weight: .semibold))
                Text("Private mode sends nothing except your requests to the AI you chose: no anonymous usage data and no update checks. "
                     + "Sharing sends anonymous usage data and checks GitHub for updates once a day. You can change this under General.")
                    .font(.rowDetail).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                HStack {
                    Button("Keep Private") { privacy.set(private: true) }.buttonStyle(.borderedProminent).tint(.dive)
                    Button("Share Usage Data") { privacy.set(private: false) }
                    Spacer()
                    Link("What is sent", destination: Analytics.privacyLink).font(.rowDetail)
                }
            }
            .padding(Space.m)
            .background(Color.dive.opacity(0.08), in: RoundedRectangle(cornerRadius: Space.card, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: Space.card, style: .continuous).strokeBorder(Color.dive.opacity(0.25)))
        }
    }
}

/// The master switch above the usage data switch.
struct PrivacyToggle: View {
    @ObservedObject private var privacy = PrivacyMode.shared
    var body: some View {
        let forced = Privacy.choice(false) == .private
        ToggleRow(title: Privacy.title, symbol: "lock.shield.fill", tint: .dive,
                  detail: forced ? "On: OSMODIVE_PRIVATE is set." : privacy.isPrivate ? Privacy.note : "Usage data and update checks follow their own switches.",
                  isOn: Binding(get: { privacy.isPrivate }, set: { privacy.set(private: $0) }))
            .disabled(forced)
        RowDivider()
    }
}
