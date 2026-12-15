import AppKit
import Darwin

final class ClipboardApp: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private let server = ClipboardServer()
    private let discovery = DiscoveryResponder()
    private var discoveryStarted = false
    private var pairingDeadline: Date?
    private let clipboard = NSPasteboard.general
    private let preferences = UserDefaults.standard
    private let menu = NSMenu()
    private let statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
    private var identity: DeviceIdentity?
    private var lastChange = 0
    private var timer: Timer?
    private var status = "Starting…"
    private var paused: Bool { preferences.bool(forKey: "paused") }
    private var peer: String? { preferences.string(forKey: "peerFingerprint") }

    func applicationDidFinishLaunching(_ notification: Notification) {
        statusItem.button?.title = "Clipboard"
        statusItem.button?.toolTip = "Universal Clipboard"
        statusItem.menu = menu
        menu.delegate = self
        lastChange = clipboard.changeCount
        server.statusChanged = { [weak self] in self?.status = $0 }
        server.connected = { [weak self] in
            guard let self else { return }
            self.lastChange = self.clipboard.changeCount
        }
        server.received = { [weak self] in self?.apply($0) }
        server.confirmPairing = { [weak self] code in self?.confirm(code) ?? false }
        server.pairingComplete = { [weak self] fingerprint in
            guard let self else { return }
            self.preferences.set(fingerprint, forKey: "peerFingerprint")
            self.preferences.set(false, forKey: "paused")
            self.pairingDeadline = nil
        }
        start()
        timer = Timer.scheduledTimer(withTimeInterval: 0.2, repeats: true) { [weak self] _ in
            if let self, let deadline = self.pairingDeadline, deadline <= Date() { self.start() }
            self?.pollClipboard()
            self?.server.tick()
        }
    }

    func applicationWillTerminate(_ notification: Notification) {
        timer?.invalidate()
        server.stop()
        discovery.stop()
    }

    func menuNeedsUpdate(_ menu: NSMenu) {
        menu.removeAllItems()
        let label = NSMenuItem(title: status, action: nil, keyEquivalent: "")
        menu.addItem(label)
        if pairingDeadline == nil {
            add("Pair a Windows PC…", #selector(startPairing))
        } else {
            add("Cancel Pairing", #selector(cancelPairing))
        }
        add("Manual Pairing Details…", #selector(pair))
        if peer != nil {
            add(paused ? "Resume Sync" : "Pause Sync", #selector(togglePause))
            add("Forget Windows Device…", #selector(forget))
        }
        menu.addItem(.separator())
        add("Quit Universal Clipboard", #selector(quit))
    }

    private func add(_ title: String, _ action: Selector) {
        let item = NSMenuItem(title: title, action: action, keyEquivalent: "")
        item.target = self
        menu.addItem(item)
    }

    private func start() {
        pairingDeadline = nil
        server.stop()
        if peer == nil, discoveryStarted {
            discovery.stop()
            discoveryStarted = false
        }
        do {
            if identity == nil { identity = try DeviceIdentity.load() }
            guard let identity, let peer else { status = "Pair a Windows device"; return }
            guard !paused else { status = "Sync paused"; return }
            enableDiscovery(identity)
            try server.start(identity: identity, peer: peer)
            status = "Starting listener…"
        } catch {
            status = error.localizedDescription
        }
    }

    private func enableDiscovery(_ identity: DeviceIdentity) {
        guard !discoveryStarted else { return }
        do {
            try discovery.start(fingerprint: identity.fingerprint)
            discoveryStarted = true
        } catch {
            // The manual address remains available if discovery is unavailable.
        }
    }

    @objc private func startPairing() {
        if identity == nil { start() }
        guard let identity else { show(status); return }
        do {
            enableDiscovery(identity)
            try server.start(identity: identity, peer: nil)
            pairingDeadline = Date().addingTimeInterval(90)
            status = "Ready to pair with Windows"
        } catch {
            start()
            show("Couldn't start pairing. Try Manual Pairing Details.")
        }
    }

    @objc private func cancelPairing() { start() }

    private func confirm(_ code: String) -> Bool {
        guard pairingDeadline != nil else { return false }
        pairingDeadline = Date().addingTimeInterval(75)
        let alert = NSAlert()
        alert.messageText = code
        alert.informativeText = "Compare every group with the code on your Windows PC. Choose Match only if they are the same."
        alert.addButton(withTitle: "Match")
        alert.addButton(withTitle: "Cancel")
        NSApp.activate(ignoringOtherApps: true)
        return alert.runModal() == .alertFirstButtonReturn
    }

    @objc private func pair() {
        if identity == nil { start() }
        guard let identity else { show(status); return }
        let alert = NSAlert()
        alert.messageText = "Pair with Windows"
        alert.informativeText = """
        Mac addresses: \(localIPv4().joined(separator: ", "))
        Port: 47865

        Match this Mac fingerprint on Windows. Paste or type the Windows fingerprint below.
        """
        let own = NSTextField(string: identity.fingerprint)
        own.isEditable = false
        own.isSelectable = true
        own.font = .monospacedSystemFont(ofSize: 11, weight: .regular)
        let input = NSTextField(string: peer ?? "")
        input.placeholderString = "Windows fingerprint"
        input.font = own.font
        let stack = NSStackView(views: [own, input])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.frame = NSRect(x: 0, y: 0, width: 520, height: 54)
        own.widthAnchor.constraint(equalToConstant: 520).isActive = true
        input.widthAnchor.constraint(equalToConstant: 520).isActive = true
        alert.accessoryView = stack
        alert.addButton(withTitle: "Save Pairing")
        alert.addButton(withTitle: "Close")
        NSApp.activate(ignoringOtherApps: true)
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        guard let fingerprint = normalizedFingerprint(input.stringValue) else {
            show("Enter the 64 hexadecimal characters displayed by the Windows app.")
            return
        }
        if fingerprint == peer { return }
        preferences.set(fingerprint, forKey: "peerFingerprint")
        lastChange = clipboard.changeCount
        start()
    }

    @objc private func togglePause() {
        preferences.set(!paused, forKey: "paused")
        lastChange = clipboard.changeCount
        start()
    }

    @objc private func forget() {
        let alert = NSAlert()
        alert.messageText = "Forget the paired Windows device?"
        alert.addButton(withTitle: "Forget")
        alert.addButton(withTitle: "Cancel")
        NSApp.activate(ignoringOtherApps: true)
        guard alert.runModal() == .alertFirstButtonReturn else { return }
        preferences.removeObject(forKey: "peerFingerprint")
        preferences.removeObject(forKey: "paused")
        start()
    }

    @objc private func quit() { NSApp.terminate(nil) }

    private func show(_ message: String) {
        let alert = NSAlert()
        alert.messageText = message
        alert.runModal()
    }

    private func pollClipboard() {
        let change = clipboard.changeCount
        guard change != lastChange else { return }
        lastChange = change
        guard server.isReady else { return }
        if clipboard.accessBehavior == .alwaysDeny {
            status = "Allow clipboard access in System Settings"
            return
        }
        guard let text = clipboard.string(forType: .string) else { return }
        status = "Connected to Windows"
        if clipboard.changeCount != change { return }
        let message = Message(type: "commit", id: UUID(), text: text)
        if message.validText { server.send(message) }
    }

    private func apply(_ proposal: Message) {
        pollClipboard()
        guard server.isReady, let text = proposal.text else { return }
        clipboard.clearContents()
        guard clipboard.setString(text, forType: .string) else {
            server.dropClient()
            status = "Couldn't write to the Mac clipboard"
            return
        }
        lastChange = clipboard.changeCount
        server.send(Message(type: "commit", id: proposal.id, text: text))
    }
}

private func localIPv4() -> [String] {
    var interfaces: UnsafeMutablePointer<ifaddrs>?
    guard getifaddrs(&interfaces) == 0 else { return [] }
    defer { freeifaddrs(interfaces) }
    var addresses: [String] = []
    var next = interfaces
    while let interface = next {
        let current = interface.pointee
        next = current.ifa_next
        let flags = Int32(current.ifa_flags)
        guard flags & IFF_UP != 0, flags & IFF_LOOPBACK == 0,
              let address = current.ifa_addr, address.pointee.sa_family == AF_INET else { continue }
        var host = [CChar](repeating: 0, count: Int(NI_MAXHOST))
        if getnameinfo(address, socklen_t(address.pointee.sa_len), &host, socklen_t(host.count),
                       nil, 0, NI_NUMERICHOST) == 0 {
            addresses.append(String(cString: host))
        }
    }
    return addresses
}

let app = NSApplication.shared
let delegate = ClipboardApp()
app.setActivationPolicy(.accessory)
app.delegate = delegate
app.run()
