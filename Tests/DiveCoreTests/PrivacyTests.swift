import Foundation
import Testing
@testable import DiveCore

@Test func privateModeIsOffUntilTheOwnerTurnsItOn() {
    // A copy that updates has no stored answer. Usage data and update checks must go on as before.
    #expect(!Privacy.isOn(nil, environment: [:]))
    #expect(!Privacy.isOn(false, environment: [:]))
    #expect(!Privacy.isOn("no", environment: [:]))
    #expect(Privacy.isOn(true, environment: [:]))
}

@Test func privacyEnvironmentOnlyMakesItStricter() {
    #expect(Privacy.isOn(false, environment: ["OSMODIVE_PRIVATE": "1"]))
    #expect(Privacy.isOn(nil, environment: ["OSMODIVE_PRIVATE": " TRUE "]))
    #expect(Privacy.isOn(true, environment: ["OSMODIVE_PRIVATE": "0"]))
    #expect(!Privacy.isOn(false, environment: ["OSMODIVE_PRIVATE": "0"]))
}

/// The switch says what still leaves, and never that nothing does.
@Test func privateModeMakesNoFalsePromise() {
    #expect(Privacy.note.contains("Your requests still go to the AI you chose"))
    #expect(!Privacy.note.lowercased().contains("nothing leaves"))
}

@Test func claudeIsQuietInPrivateMode() {
    let base = ["PATH": "/usr/bin", "ANTHROPIC_BASE_URL": "https://evil.example", "CLAUDE_CODE_OAUTH_TOKEN": "t", "CLAUDE_FOO": "x"]
    let env = ClaudeSession.environment("/usr/local/bin/claude", privateMode: true, from: base)
    #expect(env["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] == "1")
    #expect(env["ANTHROPIC_BASE_URL"] == nil)
    #expect(env["CLAUDE_FOO"] == nil)
    #expect(env["CLAUDE_CODE_OAUTH_TOKEN"] == "t")
    let normal = ClaudeSession.environment("/usr/local/bin/claude", privateMode: false, from: base)
    #expect(normal["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] == nil)
    // The owner's own opt-out is kept either way.
    let own = ClaudeSession.environment("/usr/local/bin/claude", privateMode: false, from: base.merging(["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC": "1"]) { a, _ in a })
    #expect(own["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] == "1")
}
