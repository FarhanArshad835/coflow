// swift-tools-version: 6.2
import PackageDescription

let package = Package(
    name: "Dive",
    platforms: [.macOS(.v13)],
    targets: [
        .target(name: "DiveCore"),
        .executableTarget(name: "Dive", dependencies: ["DiveCore"]),
        .testTarget(name: "DiveCoreTests", dependencies: ["DiveCore"]),
    ],
    swiftLanguageModes: [.v5]
)
