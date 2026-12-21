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
