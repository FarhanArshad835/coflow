import Foundation

/// Private mode: one switch, off unless the owner turns it on. It stops OsmoDive's own background traffic: anonymous usage
/// data, update checks, and Claude Code's telemetry, error reports and auto-updater.
/// It does not change what a request sends: the owner's words, control names and allowed pictures still go to the AI they chose.
public enum Privacy {
    /// The UserDefaults key. Only true turns private mode on, so a copy that never saw the switch works as before.
    public static let key = "privateMode"

    /// The stored switch, or OSMODIVE_PRIVATE=1. The environment can only make it stricter.
    public static func isOn(_ stored: Any?, environment: [String: String] = ProcessInfo.processInfo.environment) -> Bool {
        forced(environment) || stored as? Bool == true
    }

    /// OSMODIVE_PRIVATE asks for private mode, so the switch has no effect.
    public static func forced(_ environment: [String: String] = ProcessInfo.processInfo.environment) -> Bool {
        ["1", "true", "yes", "on"].contains(environment["OSMODIVE_PRIVATE"]?.trimmingCharacters(in: .whitespaces).lowercased() ?? "")
    }

    public static var current: Bool { isOn(UserDefaults.standard.object(forKey: key)) }

    /// Turns off Claude Code's own telemetry, error reports and auto-updater in the process OsmoDive starts.
    public static let quietClaude = ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC": "1"]

    public static let title = "Private mode"
    public static let note = "Turns off usage data, update checks and Claude Code's own telemetry. Your requests still go to the AI you chose."
}
