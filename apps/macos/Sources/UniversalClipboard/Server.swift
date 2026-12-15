import Foundation
import Network
import Security

final class ClipboardServer {
    static let port: NWEndpoint.Port = 47865
    var statusChanged: (String) -> Void = { _ in }
    var connected: () -> Void = {}
    var received: (Message) -> Void = { _ in }

    private var listener: NWListener?
    private var client: NWConnection?
    private var handshakeComplete = false
    private var lastTraffic: TimeInterval = 0
    private var lastPing: TimeInterval = 0

    var isReady: Bool { handshakeComplete }

    func start(identity: DeviceIdentity, peer: String) throws {
        stop()
        let tls = NWProtocolTLS.Options()
        let options = tls.securityProtocolOptions
        sec_protocol_options_set_min_tls_protocol_version(options, .TLSv13)
        sec_protocol_options_set_local_identity(options, identity.identity)
        sec_protocol_options_set_peer_authentication_required(options, true)
        sec_protocol_options_set_tls_resumption_enabled(options, false)
        sec_protocol_options_set_verify_block(options, { _, trust, complete in
            let securityTrust = sec_trust_copy_ref(trust).takeRetainedValue()
            let chain = SecTrustCopyCertificateChain(securityTrust) as? [SecCertificate]
            complete(chain?.first.map(DeviceIdentity.fingerprint(of:)) == peer)
        }, .main)

        let server = try NWListener(using: NWParameters(tls: tls, tcp: .init()), on: Self.port)
        listener = server
        server.stateUpdateHandler = { [weak self, weak server] state in
            guard let self, let server, self.listener === server else { return }
            switch state {
            case .ready: self.statusChanged("Waiting for Windows")
            case .failed: self.stop(); self.statusChanged("Can't listen on port 47865")
            default: break
            }
        }
        server.newConnectionHandler = { [weak self, weak server] connection in
            guard let self, let server, self.listener === server else { connection.cancel(); return }
            self.accept(connection)
        }
        server.start(queue: .main)
    }

    func stop() {
        listener?.cancel()
        listener = nil
        dropClient()
    }

    func dropClient() {
        let connection = client
        client = nil
        handshakeComplete = false
        connection?.cancel()
        if listener != nil { statusChanged("Waiting for Windows") }
    }

    func tick() {
        guard client != nil else { return }
        let now = ProcessInfo.processInfo.systemUptime
        if now - lastTraffic > 15 { dropClient(); return }
        if handshakeComplete, now - lastPing >= 5 {
            lastPing = now
            send(Message(type: "ping"))
        }
    }

    func send(_ message: Message) {
        guard let connection = client, let data = try? message.encoded() else { return }
        connection.send(content: data, completion: .contentProcessed { [weak self, weak connection] error in
            guard let self, let connection, self.client === connection, error != nil else { return }
            self.dropClient()
        })
    }

    private func accept(_ connection: NWConnection) {
        guard client == nil else { connection.cancel(); return }
        client = connection
        lastTraffic = ProcessInfo.processInfo.systemUptime
        lastPing = lastTraffic
        connection.stateUpdateHandler = { [weak self, weak connection] state in
            guard let self, let connection, self.client === connection else { return }
            switch state {
            case .ready: self.readHeader(connection)
            case .failed, .cancelled: self.dropClient()
            default: break
            }
        }
        connection.start(queue: .main)
    }

    private func readHeader(_ connection: NWConnection) {
        connection.receive(minimumIncompleteLength: 4, maximumLength: 4) { [weak self, weak connection] data, _, _, error in
            guard let self, let connection, self.client === connection else { return }
            guard error == nil, let data, let count = try? Message.length(data) else { self.dropClient(); return }
            self.readBody(connection, count: count)
        }
    }

    private func readBody(_ connection: NWConnection, count: Int) {
        connection.receive(minimumIncompleteLength: count, maximumLength: count) { [weak self, weak connection] data, _, _, error in
            guard let self, let connection, self.client === connection else { return }
            guard error == nil, let data, data.count == count,
                  let message = try? JSONDecoder().decode(Message.self, from: data),
                  self.handle(message) else { self.dropClient(); return }
            self.lastTraffic = ProcessInfo.processInfo.systemUptime
            if self.client === connection { self.readHeader(connection) }
        }
    }

    private func handle(_ message: Message) -> Bool {
        if !handshakeComplete {
            guard message.type == "hello", message.version == 1 else { return false }
            connected()
            handshakeComplete = true
            send(Message(type: "hello", version: 1))
            statusChanged("Connected to Windows")
            return true
        }
        switch message.type {
        case "pong": return true
        case "proposal" where message.validText: received(message); return true
        default: return false
        }
    }
}
