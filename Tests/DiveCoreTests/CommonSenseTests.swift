import Testing
@testable import DiveCore

/// The model writes calculator signs as keys. Each must press the sign, never Equals.
@Test func keySignsMeanTheSign() {
    #expect(Keys.parse("+") == ["shift", "="])
    #expect(Keys.parse(" plus ") == ["shift", "="])
    #expect(Keys.parse("*") == ["shift", "8"])
    #expect(Keys.parse("shift+equal") == ["shift", "="])
    #expect(Keys.parse("equals") == ["="])
    #expect(Step.parse("key +") == .key(["shift", "="]))
    #expect(Step.parse("key shift+equal") == .key(["shift", "="]))
    // With a modifier, plus is still the = key: cmd+plus zooms in.
    #expect(Keys.parse("cmd+plus") == ["cmd", "="])
    #expect(Keys.parse("cmd+=") == ["cmd", "="])
    #expect(Keys.parse("option+shift+s") == ["option", "shift", "s"])
}

/// A named place is clicked, and a missing one is looked for where a person would, never searched for first.
@Test func promptGoesWhereAPersonWould() {
    let rules = Prompt.system
    #expect(rules.contains("Go the way a person would."))
    #expect(rules.contains("A listed name beats a search."))
    #expect(rules.contains("After a few such tries, say in one short sentence what you could not find, then done."))
    #expect(!rules.contains("Never say it cannot be done"))
    // Only questions get a say: commands still end with done alone.
    #expect(rules.contains("When the owner asked a question, answer as say"))
    #expect(!rules.contains("Give every answer as say"))
    #expect(rules.contains("after their last step write done, with no read and no say"))
    #expect(!rules.contains("\u{2014}"))
}

/// Real round 2 of "open Spotify, search for Radiohead and open the artist page" from the on-screen bench (2026-12-21).
/// Round 1 had already searched, so typing again made "RadioheadRadiohead" and Return stopped at a question.
@Test func neverTypesASearchTwice() {
    let searched = ["open Spotify", #"web spotify "Radiohead""#, "look"].compactMap(Step.parse).compactMap { step -> String? in
        if case .web(_, let words) = step { words } else { nil }
    }
    #expect(searched == ["Radiohead"])
    let reply = ["The search field is listed, so I'll type there and go on from the results.", #"type 30 "Radiohead""#, "key return"].map(Step.parse)
    let box = Target(role: "field", label: "What do you want to play?")
    #expect(reply[0] == nil)
    #expect(reply.map { $0.map { Step.retypes($0, into: box, searched: searched) } ?? false } == [false, true, false])
    // Case, spaces and signs do not make it new. A native search field counts too.
    #expect(Step.retypes(.type(nil, " radiohead. "), into: Target(role: "search", label: "Search"), searched: searched))
    // Other words, a message, a page, a password and an unknown place are typed as always.
    #expect(!Step.retypes(.type(30, "Radiohead live"), into: box, searched: searched))
    #expect(!Step.retypes(.type(4, "Radiohead"), into: Target(role: "textarea", label: "Message"), searched: searched))
    #expect(!Step.retypes(.type(4, "Radiohead"), into: Target(role: "password", label: "Password"), searched: searched))
    #expect(!Step.retypes(.type(nil, "Radiohead"), into: nil, searched: searched))
    #expect(!Step.retypes(.type(30, "Radiohead"), into: box, searched: []))
    #expect(!Step.retypes(.type(30, ""), into: box, searched: [""]))
}

@Test func promptOpensResultsInsteadOfSearchingAgain() {
    #expect(Prompt.system.contains("the words are already in its search field: never type them again."))
    #expect(Prompt.system.contains(#"web spotify "Radiohead", click 0 "Radiohead", done."#))
}
