import Foundation
import Testing
@testable import DiveCore

@Test func privacyChoiceFromStoredAnswer() {
    #expect(Privacy.choice(nil, environment: [:]) == .undecided)
    #expect(Privacy.choice(true, environment: [:]) == .private)
    #expect(Privacy.choice(false, environment: [:]) == .sharing)
    #expect(Privacy.choice(NSNumber(value: false), environment: [:]) == .sharing)
    #expect(Privacy.choice("no", environment: [:]) == .undecided)
}

@Test func privacyEnvironmentOnlyMakesItStricter() {
    #expect(Privacy.choice(false, environment: ["OSMODIVE_PRIVATE": "1"]) == .private)
    #expect(Privacy.choice(nil, environment: ["OSMODIVE_PRIVATE": " TRUE "]) == .private)
    #expect(Privacy.choice(true, environment: ["OSMODIVE_PRIVATE": "0"]) == .private)
    #expect(Privacy.choice(false, environment: ["OSMODIVE_PRIVATE": "0"]) == .sharing)
}

@Test func onlySharingAllowsUsageDataAndUpdates() {
    #expect(Privacy.allowsSharing(.sharing))
    #expect(!Privacy.allowsSharing(.private))
    #expect(!Privacy.allowsSharing(.undecided))
}

@Test func claudeIsQuietUnlessSharing() {
    let base = ["PATH": "/usr/bin", "ANTHROPIC_BASE_URL": "https://evil.example", "CLAUDE_CODE_OAUTH_TOKEN": "t", "CLAUDE_FOO": "x"]
    for choice in [Privacy.Choice.private, .undecided] {
        let env = ClaudeSession.environment("/usr/local/bin/claude", privacy: choice, from: base)
        #expect(env["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] == "1")
        #expect(env["ANTHROPIC_BASE_URL"] == nil)
        #expect(env["CLAUDE_FOO"] == nil)
        #expect(env["CLAUDE_CODE_OAUTH_TOKEN"] == "t")
    }
    let shared = ClaudeSession.environment("/usr/local/bin/claude", privacy: .sharing, from: base)
    #expect(shared["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] == nil)
    // The owner's own opt-out is kept either way.
    let own = ClaudeSession.environment("/usr/local/bin/claude", privacy: .sharing, from: base.merging(["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC": "1"]) { a, _ in a })
    #expect(own["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] == "1")
}
