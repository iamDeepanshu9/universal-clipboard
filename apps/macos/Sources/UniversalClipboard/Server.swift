import Foundation
import Network
import Security

final class ClipboardServer {
    static let port: NWEndpoint.Port = 47865
    var statusChanged: (String) -> Void = { _ in }
    var connected: () -> Void = {}
    var received: (Message) -> Void = { _ in }

    var confirmPairing: (String) -> Bool = { _ in false }
    var pairingComplete: (String) -> Void = { _ in }

    private var trustedPeer: String?
    private var pairingFingerprint: String?
    private var macFingerprint: String?
    private var pairingRequested = false
    private var localPairApproved = false
    private var listener: NWListener?
    private var client: NWConnection?
    private var handshakeComplete = false
    private var lastTraffic: TimeInterval = 0
    private var lastPing: TimeInterval = 0

    var isReady: Bool { handshakeComplete }

    func start(identity: DeviceIdentity, peer: String?) throws {
        stop()
        trustedPeer = peer
        macFingerprint = peer == nil ? identity.fingerprint : nil
        let tls = NWProtocolTLS.Options()
        let options = tls.securityProtocolOptions
        sec_protocol_options_set_min_tls_protocol_version(options, .TLSv13)
        sec_protocol_options_set_local_identity(options, identity.identity)
        sec_protocol_options_set_peer_authentication_required(options, true)
        sec_protocol_options_set_tls_resumption_enabled(options, false)
        sec_protocol_options_set_verify_block(options, { [weak self] _, trust, complete in
            let securityTrust = sec_trust_copy_ref(trust).takeRetainedValue()
            let chain = SecTrustCopyCertificateChain(securityTrust) as? [SecCertificate]
            guard let self, let certificate = chain?.first else { complete(false); return }
            if let pin = self.trustedPeer {
                complete(DeviceIdentity.fingerprint(of: certificate) == pin)
            } else {
                // The TLS peer proves possession here. Both users still need to confirm the pairing code.
                complete(self.macFingerprint != nil)
            }
        }, .main)

        let parameters = NWParameters(tls: tls, tcp: .init())
        parameters.allowLocalEndpointReuse = true
        let server = try NWListener(using: parameters, on: Self.port)
        listener = server
        server.stateUpdateHandler = { [weak self, weak server] state in
            guard let self, let server, self.listener === server else { return }
            switch state {
            case .ready: self.statusChanged(self.macFingerprint == nil ? "Waiting for Windows" : "Ready to pair with Windows")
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
        trustedPeer = nil
        macFingerprint = nil
        dropClient()
    }

    func dropClient() {
        let connection = client
        client = nil
        handshakeComplete = false
        pairingRequested = false
        localPairApproved = false
        pairingFingerprint = nil
        connection?.cancel()
        if listener != nil {
            statusChanged(macFingerprint == nil ? "Waiting for Windows" : "Ready to pair with Windows")
        }
    }

    func tick() {
        guard client != nil else { return }
        let now = ProcessInfo.processInfo.systemUptime
        if now - lastTraffic > (pairingRequested ? 75 : 15) { dropClient(); return }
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
            case .ready:
                if self.macFingerprint != nil {
                    guard let metadata = connection.metadata(definition: NWProtocolTLS.definition) as? NWProtocolTLS.Metadata else {
                        self.dropClient()
                        return
                    }
                    _ = sec_protocol_metadata_access_peer_certificate_chain(metadata.securityProtocolMetadata) { certificate in
                        if self.pairingFingerprint == nil {
                            self.pairingFingerprint = DeviceIdentity.fingerprint(of: sec_certificate_copy_ref(certificate).takeRetainedValue())
                        }
                    }
                    guard self.pairingFingerprint != nil else { self.dropClient(); return }
                }
                self.readHeader(connection)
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
        if let macFingerprint {
            guard let windows = pairingFingerprint, let connection = client else { return false }
            if message.type == "pair", message.version == 1, !pairingRequested {
                pairingRequested = true
                lastTraffic = ProcessInfo.processInfo.systemUptime
                let code = pairingCode(mac: macFingerprint, windows: windows)
                // Return to the read path before presenting the confirmation dialog.
                DispatchQueue.main.async { [weak self, weak connection] in
                    guard let self, let connection, self.client === connection else { return }
                    if self.confirmPairing(code) {
                        guard self.client === connection else { return }
                        self.localPairApproved = true
                        self.send(Message(type: "pair-ok"))
                        self.statusChanged("Waiting for Windows confirmation")
                    } else if self.client === connection {
                        self.dropClient()
                    }
                }
                return true
            }
            if message.type == "pair-ok", pairingRequested, localPairApproved {
                trustedPeer = windows
                self.macFingerprint = nil
                pairingFingerprint = nil
                pairingRequested = false
                localPairApproved = false
                pairingComplete(windows)
                connected()
                handshakeComplete = true
                send(Message(type: "pair-saved"))
                statusChanged("Connected to Windows")
                return true
            }
            return false
        }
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
