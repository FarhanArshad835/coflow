import AppKit
import DiveCore

/// Removes OsmoDive's own dead rows from the macOS permission list after an update that changed the signature, then lets
/// macOS ask again. Support/install compares the signatures and leaves the note. This gives nothing: only the owner can
/// switch a permission on.
@MainActor enum StalePermissions {
    static func clear(pictures: Bool) {
        guard !testing, let id = Bundle.main.bundleIdentifier else { return }
        let key = "signerChanged"
        let stale = Updates.stalePermissions(path: Bundle.main.bundlePath, signerChanged: UserDefaults.standard.bool(forKey: key),
                                             trusted: AXIsProcessTrusted(), pictures: pictures, sees: !pictures || Look.allowed)
        UserDefaults.standard.removeObject(forKey: key)
        for service in stale {
            let p = Process()
            p.executableURL = URL(fileURLWithPath: "/usr/bin/tccutil")
            p.arguments = ["reset", service, id]
            p.standardOutput = FileHandle.nullDevice; p.standardError = FileHandle.nullDevice
            do { try p.run(); p.waitUntilExit() } catch { continue }
        }
        // Accessibility is asked for right after this. This puts a fresh row in the Screen Recording list.
        if stale.contains("ScreenCapture") { CGRequestScreenCaptureAccess() }
    }
}
