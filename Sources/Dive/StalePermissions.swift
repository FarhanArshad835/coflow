import AppKit
import DiveCore

/// Removes OsmoDive's own dead rows from the macOS permission list after an update, then lets macOS ask again.
/// This gives nothing: only the owner can switch a permission on.
@MainActor enum StalePermissions {
    static func clear(pictures: Bool) {
        guard !testing, let id = Bundle.main.bundleIdentifier, let program = Bundle.main.executableURL,
              let made = (try? program.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate else { return }
        let build = String(Int(made.timeIntervalSince1970)), key = "permissionsBuild"
        let stale = Updates.stalePermissions(path: Bundle.main.bundlePath, build: build, lastBuild: UserDefaults.standard.string(forKey: key),
                                             trusted: AXIsProcessTrusted(), pictures: pictures, sees: !pictures || Look.allowed)
        UserDefaults.standard.set(build, forKey: key)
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
