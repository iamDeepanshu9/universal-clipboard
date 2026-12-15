"""Exercise the Mac's discovery, TLS enrollment, and pinned reconnect on loopback."""

import hashlib
import json
import pathlib
import queue
import socket
import ssl
import struct
import subprocess
import tempfile
import threading
import time
import uuid


def receive_exact(connection, size):
    data = bytearray()
    while len(data) < size:
        chunk = connection.recv(size - len(data))
        if not chunk:
            raise ConnectionError("Peer closed mid-frame")
        data.extend(chunk)
    return data


def send(connection, message):
    payload = json.dumps(message).encode()
    connection.sendall(struct.pack(">I", len(payload)) + payload)


def receive(connection):
    length, = struct.unpack(">I", receive_exact(connection, 4))
    return json.loads(receive_exact(connection, length))


def discover():
    nonce = uuid.uuid4().hex
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as client:
        client.settimeout(5)
        client.sendto(f"UniversalClipboard Discover {nonce}".encode(), ("127.0.0.1", 47866))
        payload, address = client.recvfrom(1024)
    reply = json.loads(payload)
    assert reply["nonce"] == nonce and address[1] == 47866, reply
    return reply["fingerprint"]


def wait_for(lines, expected):
    deadline = time.monotonic() + 10
    while time.monotonic() < deadline:
        line = lines.get(timeout=max(0.1, deadline - time.monotonic()))
        if line == expected:
            return
    raise RuntimeError(f"Mac didn't report {expected}")


with tempfile.TemporaryDirectory() as temporary:
    root = pathlib.Path(temporary)
    key, certificate = root / "client.key", root / "client.pem"
    subprocess.run(
        ["/usr/bin/openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
         "-subj", "/CN=Test-Windows", "-keyout", str(key), "-out", str(certificate)],
        check=True, capture_output=True,
    )
    client_fingerprint = hashlib.sha256(ssl.PEM_cert_to_DER_cert(certificate.read_text())).hexdigest()
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.minimum_version = ssl.TLSVersion.TLSv1_3
    context.check_hostname = False
    context.verify_mode = ssl.CERT_NONE
    context.load_cert_chain(certificate, key)

    def connect(mac_fingerprint):
        raw = socket.create_connection(("127.0.0.1", 47865), timeout=5)
        connection = context.wrap_socket(raw, server_hostname="localhost")
        actual = hashlib.sha256(connection.getpeercert(binary_form=True)).hexdigest()
        assert actual == mac_fingerprint
        return connection

    process = subprocess.Popen(
        ["artifacts/macos-pairing-smoke", temporary], stdout=subprocess.PIPE, text=True
    )
    lines = queue.Queue()

    def read_status():
        for line in process.stdout:
            lines.put(line.strip())
            print(line.strip(), flush=True)

    threading.Thread(target=read_status, daemon=True).start()
    try:
        wait_for(lines, "Ready to pair with Windows")
        fingerprint = discover()
        with connect(fingerprint) as connection:
            send(connection, {"type": "pair", "version": 1})
            assert receive(connection)["type"] == "pair-ok"
            label = f"UniversalClipboard Pair v1:{fingerprint}:{client_fingerprint}"
            code = hashlib.sha256(label.encode()).hexdigest()[:20].upper()
            wait_for(lines, "CODE: " + " ".join(code[i:i + 4] for i in range(0, 20, 4)))
            send(connection, {"type": "pair-ok"})
            assert receive(connection)["type"] == "pair-saved"
        wait_for(lines, "Waiting for Windows")
        with connect(fingerprint) as connection:
            send(connection, {"type": "hello", "version": 1})
            assert receive(connection) == {"type": "hello", "version": 1}
            proposal = {"type": "proposal", "id": str(uuid.uuid4()), "text": "Hello\nWindows 👋"}
            send(connection, proposal)
            commit = receive(connection)
            assert commit["type"] == "commit" and commit["text"] == proposal["text"]
            assert commit["id"].lower() == proposal["id"]
        print("Discovery, pairing code, pinned reconnect, and clipboard exchange passed")
    finally:
        process.terminate()
        process.wait(timeout=5)
