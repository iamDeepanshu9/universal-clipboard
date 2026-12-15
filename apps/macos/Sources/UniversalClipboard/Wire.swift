import CryptoKit
import Foundation

struct Message: Codable, Equatable {
    static let maxTextBytes = 256 * 1024
    static let maxFrameBytes = 2 * 1024 * 1024

    let type: String
    var id: UUID?
    var text: String?
    var version: Int?

    var validText: Bool {
        guard let text else { return false }
        return id != nil && !text.isEmpty && !text.utf8.contains(0) && text.utf8.count <= Self.maxTextBytes
    }

    func encoded() throws -> Data {
        let payload = try JSONEncoder().encode(self)
        guard payload.count <= Self.maxFrameBytes else { throw WireError.invalidFrame }
        var length = UInt32(payload.count).bigEndian
        var result = withUnsafeBytes(of: &length) { Data($0) }
        result.append(payload)
        return result
    }

    static func length(_ header: Data) throws -> Int {
        guard header.count == 4 else { throw WireError.invalidFrame }
        let count = header.reduce(0) { ($0 << 8) | Int($1) }
        guard (1...maxFrameBytes).contains(count) else { throw WireError.invalidFrame }
        return count
    }
}

enum WireError: Error {
    case invalidFrame
}

func normalizedFingerprint(_ value: String) -> String? {
    let hex = value.lowercased().filter { !$0.isWhitespace && $0 != ":" }
    let bytes = hex.utf8
    guard bytes.count == 64, bytes.allSatisfy({ (48...57).contains($0) || (97...102).contains($0) }) else {
        return nil
    }
    return hex
}

func pairingCode(mac: String, windows: String) -> String {
    let data = Data("UniversalClipboard Pair v1:\(mac):\(windows)".utf8)
    let hex = Array(SHA256.hash(data: data).prefix(10).map { String(format: "%02X", $0) })
    return stride(from: 0, to: hex.count, by: 2)
        .map { hex[$0] + hex[$0 + 1] }.joined(separator: " ")
}
