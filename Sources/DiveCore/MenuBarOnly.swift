import Foundation

/// "Menu bar only": no Dock icon and no window until the owner opens OsmoDive. Off unless switched on.
public enum MenuBarOnly {
    public static let key = "menuBarOnly"
    public static let title = "Menu bar only"
    public static let note = "Starts without a window. The Dock icon shows only while this window is open."

    public static func isOn(_ defaults: UserDefaults = .standard) -> Bool { defaults.bool(forKey: key) }

    /// The Dock icon stays while the window is open, so the window keeps its menus and its place in Command-Tab.
    public static func dockIcon(on: Bool, windowOpen: Bool) -> Bool { !on || windowOpen }

    /// Without Accessibility OsmoDive cannot work yet, so the window still opens to say what to do.
    public static func windowAtStart(on: Bool, trusted: Bool) -> Bool { !on || !trusted }
}
