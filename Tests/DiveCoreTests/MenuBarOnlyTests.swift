import Foundation
import Testing
@testable import DiveCore

@Test func menuBarOnlyIsOffUntilSwitchedOn() throws {
    let name = "menu-bar-only-\(UUID().uuidString)"
    let defaults = try #require(UserDefaults(suiteName: name))
    defer { defaults.removePersistentDomain(forName: name) }
    #expect(!MenuBarOnly.isOn(defaults))
    defaults.set(true, forKey: MenuBarOnly.key)
    #expect(MenuBarOnly.isOn(defaults))
}

@Test func theDockIconFollowsTheWindowInMenuBarOnly() {
    #expect(MenuBarOnly.dockIcon(on: false, windowOpen: false))
    #expect(MenuBarOnly.dockIcon(on: false, windowOpen: true))
    #expect(!MenuBarOnly.dockIcon(on: true, windowOpen: false))
    #expect(MenuBarOnly.dockIcon(on: true, windowOpen: true))
}

@Test func theWindowOpensAtStartUnlessMenuBarOnlyIsReady() {
    #expect(MenuBarOnly.windowAtStart(on: false, trusted: true))
    #expect(!MenuBarOnly.windowAtStart(on: true, trusted: true))
    #expect(MenuBarOnly.windowAtStart(on: true, trusted: false))
}
