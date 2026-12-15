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
    def client_identity(name):
        key, certificate = root / f"{name}.key", root / f"{name}.pem"
        subprocess.run(
            ["/usr/bin/openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
             "-subj", f"/CN={name}", "-keyout", str(key), "-out", str(certificate)],
            check=True, capture_output=True,
        )
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
        context.minimum_version = ssl.TLSVersion.TLSv1_3
        context.check_hostname = False
        context.verify_mode = ssl.CERT_NONE
        context.load_cert_chain(certificate, key)
        fingerprint = hashlib.sha256(ssl.PEM_cert_to_DER_cert(certificate.read_text())).hexdigest()
        return context, fingerprint

    context, client_fingerprint = client_identity("Paired-Windows")
    unpaired, _ = client_identity("Unpaired-Windows")

    def connect(mac_fingerprint, tls=context):
        raw = socket.create_connection(("127.0.0.1", 47865), timeout=5)
        connection = tls.wrap_socket(raw, server_hostname="localhost")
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
            proposal = {"type": "proposal", "id": str(uuid.uuid4()), "text": "Hello\nWindows 👋"}
            send(connection, proposal)
            commit = receive(connection)
            assert commit["type"] == "commit" and commit["text"] == proposal["text"]
            assert commit["id"].lower() == proposal["id"]

        wait_for(lines, "Connected to Windows")
        wait_for(lines, "Waiting for Windows")
        try:
            with connect(fingerprint, unpaired) as connection:
                send(connection, {"type": "hello", "version": 1})
                raise AssertionError(f"Mac accepted an unpaired certificate: {receive(connection)}")
        except (ssl.SSLError, ConnectionError):
            pass
        wait_for(lines, "Waiting for Windows")
        with connect(fingerprint) as connection:
            send(connection, {"type": "hello", "version": 1})
            assert receive(connection) == {"type": "hello", "version": 1}
        print("Discovery, pairing, clipboard exchange on the same connection, and pinned reconnect passed")
    finally:
        process.terminate()
        process.wait(timeout=5)
