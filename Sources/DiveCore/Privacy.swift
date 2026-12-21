import Foundation

/// Private mode: nothing leaves the Mac except the requests that go to the AI the owner chose.
/// No anonymous usage data, no update checks, and Claude Code is started with its own non-essential traffic off.
/// The owner chooses once, in Support/install or on the first launch. Until then OsmoDive behaves as private.
public enum Privacy {
    /// The UserDefaults key. True is private, false is sharing, missing is not chosen yet.
    public static let key = "privateMode"

    public enum Choice: String, Equatable, Sendable {
        /// Not chosen yet. Treated as private, so nothing is sent before the owner answers.
        case undecided
        case `private`
        /// The owner allowed usage data and update checks. Each still has its own switch.
        case sharing
    }

    /// The stored answer, unless OSMODIVE_PRIVATE asks for private mode. The environment can only make it stricter.
    public static func choice(_ stored: Any?, environment: [String: String] = ProcessInfo.processInfo.environment) -> Choice {
        if let v = environment["OSMODIVE_PRIVATE"]?.trimmingCharacters(in: .whitespaces).lowercased(), ["1", "true", "yes", "on"].contains(v) { return .private }
        switch stored as? Bool {
        case true?: return .private
        case false?: return .sharing
        case nil: return .undecided
        }
    }

    public static var current: Choice { choice(UserDefaults.standard.object(forKey: key)) }

    /// Usage data and update checks run only after the owner chose to share.
    public static func allowsSharing(_ choice: Choice) -> Bool { choice == .sharing }

    /// Turns off Claude Code's own telemetry, error reports and auto-updater in the process OsmoDive starts.
    public static let quietClaude = ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC": "1"]

    /// What Support/install and the first launch show.
    public static let title = "Private mode"
    public static let note = "Nothing leaves this Mac except your requests to the AI you chose. No usage data, no update checks."
    public static let question = "Keep everything on this Mac?"
}
