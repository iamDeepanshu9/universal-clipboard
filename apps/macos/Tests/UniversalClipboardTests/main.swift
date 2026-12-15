import Foundation

func reject(_ header: Data) {
    do {
        _ = try Message.length(header)
        fatalError("Accepted invalid frame")
    } catch WireError.invalidFrame {
        return
    } catch {
        fatalError("Unexpected frame error")
    }
}

let fixture = try Data(contentsOf: URL(fileURLWithPath: "protocol/proposal.json"))
let message = try JSONDecoder().decode(Message.self, from: fixture)
precondition(message.validText && message.text == "Hello\nWindows 👋")
let frame = try message.encoded()
precondition(Array(frame.dropFirst(4)).count == (try! Message.length(Data(frame.prefix(4)))))
let roundTrip = try JSONDecoder().decode(Message.self, from: frame.dropFirst(4))
precondition(roundTrip == message)
reject(Data([0, 0, 0, 0]))
reject(Data([0, 32, 0, 1]))
reject(Data([0, 32]))
precondition(normalizedFingerprint(String(repeating: "A:", count: 32) + String(repeating: "b", count: 32))
             == String(repeating: "a", count: 32) + String(repeating: "b", count: 32))
precondition(normalizedFingerprint(String(repeating: "ｆ", count: 64)) == nil)
precondition(!Message(type: "proposal", id: UUID(), text: "NUL\0").validText)
precondition(!Message(type: "proposal", id: UUID(), text: String(repeating: "🍏", count: 65_537)).validText)
precondition(pairingCode(mac: String(repeating: "a", count: 64), windows: String(repeating: "b", count: 64))
             == "2299 3423 0AE5 54FC 904F")
print("macOS protocol checks passed")
