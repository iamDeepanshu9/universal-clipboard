import Darwin
import Foundation

final class DiscoveryResponder {
    static let port: UInt16 = 47866
    private var source: DispatchSourceRead?

    func start(fingerprint: String) throws {
        stop()
        let descriptor = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP)
        guard descriptor >= 0 else { throw POSIXError(.EIO) }
        var address = sockaddr_in()
        address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = Self.port.bigEndian
        let bound = withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                bind(descriptor, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard bound == 0, fcntl(descriptor, F_SETFL, O_NONBLOCK) == 0 else {
            close(descriptor)
            throw POSIXError(.EADDRNOTAVAIL)
        }
        let source = DispatchSource.makeReadSource(fileDescriptor: descriptor, queue: .main)
        let name = Host.current().localizedName ?? "Mac"
        source.setEventHandler {
            Self.respond(descriptor: descriptor, name: name, fingerprint: fingerprint)
        }
        source.setCancelHandler { close(descriptor) }
        self.source = source
        source.resume()
    }

    func stop() {
        source?.cancel()
        source = nil
    }

    private static func respond(descriptor: Int32, name: String, fingerprint: String) {
        var remote = sockaddr_in()
        var length = socklen_t(MemoryLayout<sockaddr_in>.size)
        var buffer = [UInt8](repeating: 0, count: 128)
        let count = withUnsafeMutablePointer(to: &remote) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                recvfrom(descriptor, &buffer, buffer.count, 0, $0, &length)
            }
        }
        let prefix = "UniversalClipboard Discover "
        guard count == prefix.utf8.count + 32,
              let request = String(bytes: buffer.prefix(count), encoding: .utf8),
              request.hasPrefix(prefix) else { return }
        let nonce = String(request.dropFirst(prefix.count))
        guard nonce.utf8.allSatisfy({ (48...57).contains($0) || (97...102).contains($0) }),
              let response = try? JSONEncoder().encode(
                DiscoveryReply(nonce: nonce, name: String(name.prefix(63)), fingerprint: fingerprint)
              ) else { return }
        response.withUnsafeBytes { bytes in
            _ = withUnsafePointer(to: &remote) {
                $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    sendto(descriptor, bytes.baseAddress, bytes.count, 0, $0, length)
                }
            }
        }
    }
}

private struct DiscoveryReply: Encodable {
    let nonce: String
    let name: String
    let fingerprint: String
}
