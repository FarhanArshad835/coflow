import Foundation

/// The wait after an action, until two reads of the screen agree. The first read that shows a change goes out at once, so the AI can think
/// about the next step while the later reads check that the screen stays as it is.
public enum Settle {
    /// A read that takes longer than this is not done twice.
    static let quickRead = 60.0

    /// `early` gets one read, before the screen is known to be still. Whoever takes it must drop it if the result differs.
    /// Without `early` the reads and waits are the plain ones: after 100 ms, then every 70 ms until two agree, nine at most.
    public static func wait<S>(readMS: Double, look: () async throws -> S, same: (S, S) -> Bool, changed: (S) -> Bool,
                               sleep: (Int) async throws -> Void, now: () -> Double, early: ((S) -> Void)?) async throws -> S {
        let began = now()
        var waiting = early
        // Only a screen that already changed is worth a turn: the old one would be wrong a moment later.
        func offer(_ s: S) { if changed(s) { waiting?(s); waiting = nil } }
        // An extra read soon after the action.
        if waiting != nil, readMS <= quickRead {
            try await sleep(40)
            offer(try await look())
        }
        let left = 100 - (now() - began)
        if left > 0 { try await sleep(Int(left.rounded(.up))) }
        var last = try await look()
        offer(last)
        for _ in 0..<8 {
            try await sleep(70)
            let next = try await look()
            if same(last, next) { return next }
            offer(next)
            last = next
        }
        return last
    }
}

/// How often one request may start its next turn early. A turn that is thrown away still uses the owner's plan or money.
public struct NextTurn: Sendable {
    private var left: Int, resting = false
    public private(set) var used = 0, dropped = 0

    public init(allowed: Int) { left = allowed }

    /// Not right after a dropped turn: the AI session that got it may still be writing its answer.
    public var ready: Bool { left > 0 && !resting }
    public mutating func round() { resting = false }
    public mutating func took() { used += 1 }
    public mutating func drop() { left -= 1; dropped += 1; resting = true }
}

/// Opens the connection to an AI server while the owner starts to talk, so the request does not wait for it.
/// It carries no key and nothing from the screen: only an empty HEAD request to a server the owner already chose.
final class Preconnect: @unchecked Sendable {
    /// Measured on 2026-12-22: after 32 idle seconds the connections to Anthropic, OpenAI and OpenRouter were still open.
    static let idle: Duration = .seconds(30)
    private let lock = NSLock()
    private var last: ContinuousClock.Instant?

    /// A real request just used the connection.
    func used() { lock.withLock { last = .now } }

    func open(_ server: URL, _ net: URLSession) {
        guard server.scheme == "https", var root = URLComponents(url: server, resolvingAgainstBaseURL: false) else { return }
        let due = lock.withLock { () -> Bool in
            if let last, last.duration(to: .now) < Self.idle { return false }
            last = .now
            return true
        }
        root.path = "/"; root.query = nil; root.user = nil; root.password = nil
        guard due, let url = root.url else { return }
        var r = URLRequest(url: url)
        r.httpMethod = "HEAD"; r.timeoutInterval = 5
        Task.detached { _ = try? await net.data(for: r) }
    }
}
