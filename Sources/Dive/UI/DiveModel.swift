import AVFoundation
import DiveCore
import Speech
import SwiftUI

/// What the window and settings read and change. The Engine is the real one; `PreviewModel` feeds
/// the --render-ui pictures, so no AI session, microphone or speech helper starts to draw them.
@MainActor protocol DiveModel: ObservableObject {
    var handsFree: Bool { get }
    func switchHandsFree(_ on: Bool)
    var nameOnly: Bool { get set }
    var asks: Bool { get set }
    var eyes: Bool { get }
    func setEyes(_ on: Bool)
    func calibrate()
    var showEyes: Bool { get set }
    var pictures: Bool { get }
    func setPictures(_ on: Bool)
    var speechSetup: SpeechSetup { get }
    /// The Parakeet model is on disk.
    var speechInstalled: Bool { get }
    /// The Parakeet helper answered.
    var speechReady: Bool { get }
    func setUpSpeech()
    /// The language OsmoDive listens in.
    var language: SpeechLanguage { get }
    func setLanguage(_ language: SpeechLanguage)
    var ai: ModelChoice { get }
    func use(_ choice: ModelChoice) throws
    /// What a double tap of right Option does, shown under Hands-free. A voice provider can change it
    /// (for example to start a voice conversation) by giving Engine its own `doubleTapHint`.
    var doubleTapHint: String { get }
}

extension DiveModel {
    var doubleTapHint: String { "Double-tap right ⌥ to switch hands-free on or off from anywhere." }
}

extension Engine: DiveModel {
    func switchHandsFree(_ on: Bool) { setHandsFree(on) }
    var speechInstalled: Bool { Parakeet.installed }
    var speechReady: Bool { parakeet.ready }
}

/// Fixed values for the pictures made by --render-ui.
@MainActor final class PreviewModel: DiveModel {
    @Published var handsFree = false
    @Published var nameOnly = false
    @Published var asks = true
    @Published var eyes = false
    @Published var showEyes = false
    @Published var pictures = false
    @Published var speechInstalled = true
    @Published var speechReady = true
    @Published var ai = ModelChoice(.claude)
    @Published var language = SpeechLanguage.english
    let speechSetup = SpeechSetup()
    func setLanguage(_ language: SpeechLanguage) { self.language = language }
    func switchHandsFree(_ on: Bool) { handsFree = on }
    func setEyes(_ on: Bool) { eyes = on }
    func calibrate() {}
    func setPictures(_ on: Bool) { pictures = on }
    func setUpSpeech() {}
    func use(_ choice: ModelChoice) throws { ai = choice }
}

/// The macOS switches OsmoDive needs. Read every second while the window is open.
struct Permissions {
    var trusted: Bool
    var sees: Bool
    var hears: (note: String, pane: String)?

    @MainActor static func now() -> Permissions { Permissions(trusted: AXIsProcessTrusted(), sees: Look.allowed, hears: hearing()) }

    /// The once-a-second check. Screen Recording is asked only while "Look at pictures" is on.
    @MainActor static func now(lookingAtPictures: Bool, before: Permissions) -> Permissions {
        Permissions(trusted: AXIsProcessTrusted(), sees: lookingAtPictures ? Look.allowed : before.sees, hears: hearing())
    }

    /// Microphone and Speech Recognition. Nil when both are allowed or not asked yet.
    static func hearing() -> (note: String, pane: String)? {
        let mic = AVCaptureDevice.authorizationStatus(for: .audio), speech = SFSpeechRecognizer.authorizationStatus()
        if mic == .denied || mic == .restricted { return ("The microphone is off for OsmoDive.", "Privacy_Microphone") }
        if speech == .denied || speech == .restricted { return ("Speech Recognition is off for OsmoDive.", "Privacy_SpeechRecognition") }
        return nil
    }
}
