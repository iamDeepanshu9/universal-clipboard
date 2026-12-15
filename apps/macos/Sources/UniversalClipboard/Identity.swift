import CryptoKit
import Foundation
import Security

struct DeviceIdentity {
    let identity: sec_identity_t
    let fingerprint: String

    static func load() throws -> Self {
        let appSupport = try FileManager.default.url(
            for: .applicationSupportDirectory, in: .userDomainMask, appropriateFor: nil, create: true
        )
        let folder = appSupport.appendingPathComponent("Universal Clipboard", isDirectory: true)
        try FileManager.default.createDirectory(
            at: folder, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700]
        )
        let file = folder.appendingPathComponent("identity.p12")
        let password = try keychainPassword(for: file)
        if !FileManager.default.fileExists(atPath: file.path) {
            try generate(in: folder, destination: file, password: password)
        }

        return try importIdentity(file, password: password)
    }

    static func importIdentity(_ file: URL, password: String) throws -> Self {
        var items: CFArray?
        let options = [kSecImportExportPassphrase: password, kSecImportToMemoryOnly: true] as CFDictionary
        let result = SecPKCS12Import(try Data(contentsOf: file) as CFData, options, &items)
        guard result == errSecSuccess,
              let item = (items as? [[String: Any]])?.first,
              let value = item[kSecImportItemIdentity as String],
              CFGetTypeID(value as CFTypeRef) == SecIdentityGetTypeID() else {
            throw IdentityError.failed
        }
        let identity = value as! SecIdentity
        var certificate: SecCertificate?
        guard SecIdentityCopyCertificate(identity, &certificate) == errSecSuccess,
              let certificate,
              let secured = sec_identity_create(identity) else {
            throw IdentityError.failed
        }
        return Self(identity: secured, fingerprint: fingerprint(of: certificate))
    }

    static func fingerprint(of certificate: SecCertificate) -> String {
        SHA256.hash(data: SecCertificateCopyData(certificate) as Data)
            .map { String(format: "%02x", $0) }.joined()
    }

    private static func keychainPassword(for file: URL) throws -> String {
        let query: [CFString: Any] = [
            kSecClass: kSecClassGenericPassword,
            kSecAttrService: "com.universalclipboard.macos",
            kSecAttrAccount: "TLS identity"
        ]
        var item: CFTypeRef?
        var lookup = query
        lookup[kSecReturnData] = true
        let status = SecItemCopyMatching(lookup as CFDictionary, &item)
        if status == errSecSuccess, let data = item as? Data, let password = String(data: data, encoding: .utf8) {
            return password
        }
        guard status == errSecItemNotFound, !FileManager.default.fileExists(atPath: file.path) else {
            throw IdentityError.failed
        }
        let password = UUID().uuidString + UUID().uuidString
        var addition = query
        addition[kSecValueData] = Data(password.utf8)
        guard SecItemAdd(addition as CFDictionary, nil) == errSecSuccess else { throw IdentityError.failed }
        return password
    }

    static func generate(in folder: URL, destination: URL, password: String) throws {
        let work = folder.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: work, withIntermediateDirectories: false,
                                               attributes: [.posixPermissions: 0o700])
        defer { try? FileManager.default.removeItem(at: work) }
        let configuration = """
        [req]
        distinguished_name = name
        x509_extensions = extensions
        prompt = no
        [name]
        CN = Universal Clipboard Mac
        [extensions]
        basicConstraints = critical,CA:FALSE
        keyUsage = critical,digitalSignature,keyEncipherment
        extendedKeyUsage = serverAuth
        """
        try configuration.write(to: work.appendingPathComponent("tls.cnf"), atomically: true, encoding: .utf8)
        try openssl(["req", "-x509", "-newkey", "rsa:2048", "-nodes", "-sha256", "-days", "1825",
                     "-config", "tls.cnf", "-keyout", "key.pem", "-out", "cert.pem"], at: work)
        // Supply the password through stdin so it stays out of the process arguments.
        try openssl(["pkcs12", "-export", "-inkey", "key.pem", "-in", "cert.pem",
                     "-out", "identity.p12", "-passout", "stdin"], at: work, input: password + "\n")
        let generated = work.appendingPathComponent("identity.p12")
        try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: generated.path)
        try FileManager.default.moveItem(at: generated, to: destination)
    }

    private static func openssl(_ arguments: [String], at folder: URL, input: String? = nil) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/openssl")
        process.arguments = arguments
        process.currentDirectoryURL = folder
        process.standardOutput = FileHandle.nullDevice
        process.standardError = FileHandle.nullDevice
        let pipe = Pipe()
        process.standardInput = pipe
        try process.run()
        if let input { try pipe.fileHandleForWriting.write(contentsOf: Data(input.utf8)) }
        try pipe.fileHandleForWriting.close()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else { throw IdentityError.failed }
    }
}

enum IdentityError: LocalizedError {
    case failed

    var errorDescription: String? { "Could not initialize the TLS identity. Check access to your login Keychain." }
}
