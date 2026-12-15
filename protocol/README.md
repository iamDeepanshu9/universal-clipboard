# Clipboard protocol v1

One Windows client connects to the Mac on TCP 47865. Both endpoints authenticate TLS 1.3 leaf certificates by the SHA-256 fingerprints entered during pairing. Each message is a four-byte unsigned big-endian length followed by that many bytes of UTF-8 JSON. Valid frames have 1 to 2,097,152 bytes. Either peer can close the connection on an invalid message.

| Sender | Type | Fields |
| --- | --- | --- |
| Windows, then Mac | `hello` | `version` set to 1 |
| Windows | `proposal` | `id` (UUID) and `text` |
| Mac | `commit` | `id` (UUID) and `text` |
| Mac | `ping` | none |
| Windows | `pong` | none |

A text update contains Unicode plain text up to 256 KiB measured in UTF-8. Empty strings and strings containing NUL are skipped. A Mac copy gets a new UUID. The Mac echoes the proposal UUID in accepted commits, so Windows can recognize its own copy and leave richer local clipboard formats available. Windows ignores earlier commits while its most recent proposal is outstanding. Clipboard writes from incoming commits are suppressed as local proposals.

Pause closes the local connection. Each new connection establishes a clipboard baseline without exchanging clipboard contents. The Mac sends a heartbeat every five seconds and either peer drops a connection after about fifteen seconds without traffic.


## Discovery and first-time pairing

Windows broadcasts `UniversalClipboard Discover ` followed by a random 32-character lowercase hexadecimal nonce to IPv4 UDP port 47866. The Mac replies to the sender with JSON containing `nonce`, `name` and its `fingerprint`. Windows uses the reply address as a candidate and treats the advertised fields as hints. After a reconnect, Windows updates the saved address only after authenticating the Mac's stored TLS pin.

While the Mac's pairing window is open, the TLS handshake requires a peer certificate on both sides and defers identity verification to the user. Windows sends `pair` with `version: 1` instead of `hello`. Both apps display the first 80 bits of SHA-256 over ASCII `UniversalClipboard Pair v1:<mac fingerprint>:<windows fingerprint>`, using lowercase SHA-256 certificate fingerprints and five groups of four uppercase hex digits for display. Both users must confirm the full code shown on the two physical screens. The Mac sends `pair-ok` after approval and Windows replies with `pair-ok` when it has also approved. The Mac installs the new pin and answers `pair-saved`. Clipboard sync starts on the same TLS connection with fresh clipboard baselines. Subsequent connections use the stored certificate pins. Clipboard messages are disabled until both devices approve.
