import Foundation

let folder = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
let identityFile = folder.appendingPathComponent("mac.p12")
try DeviceIdentity.generate(in: folder, destination: identityFile, password: "test-only")
let identity = try DeviceIdentity.importIdentity(identityFile, password: "test-only")
let discovery = DiscoveryResponder()
try discovery.start(fingerprint: identity.fingerprint)
let server = ClipboardServer()
server.statusChanged = { status in
    print(status)
    fflush(stdout)
}
server.confirmPairing = { code in
    print("CODE: \(code)")
    fflush(stdout)
    return true
}
server.pairingComplete = { fingerprint in
    do {
        try server.start(identity: identity, peer: fingerprint)
    } catch {
        fatalError("Could not restart with the Windows pin: \(error)")
    }
}
server.received = { proposal in
    server.send(Message(type: "commit", id: proposal.id, text: proposal.text))
}

try server.start(identity: identity, peer: nil)
RunLoop.main.run()
