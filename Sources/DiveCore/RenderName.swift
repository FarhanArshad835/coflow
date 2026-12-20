import Foundation

/// The folder name for `--render-ui=<name>`: letters, digits, dot, dash and underscore only, never "." or "..".
public enum RenderName {
    public static func valid(_ name: String) -> Bool {
        !name.isEmpty && name != "." && name != ".." && name.range(of: #"^[A-Za-z0-9._-]+$"#, options: .regularExpression) != nil
    }
}
