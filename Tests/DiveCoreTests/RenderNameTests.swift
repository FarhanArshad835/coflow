import DiveCore
import Testing

@Test func renderNameAcceptsPlainFolderNames() {
    for name in ["after", "before", "v2.1", "qa_round-2"] { #expect(RenderName.valid(name)) }
}

@Test func renderNameRejectsPathsAndDots() {
    for name in ["", ".", "..", "../etc", "a/b", "/tmp", "x y", "~", "a\nb"] { #expect(!RenderName.valid(name)) }
}
