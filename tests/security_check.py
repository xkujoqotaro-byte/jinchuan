"""Security boundary verification suite for JinChuan backend."""

import io
import ipaddress
import json
import ssl
import sys
import tempfile
import threading
import urllib.error
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "backend"))

from server import RequestError, create_server
from tls import create_context


def main():
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)
        ctx, _fp = create_context(root, "127.0.0.1")
        server = create_server(root / "store", root / "web", host="127.0.0.1")
        server.tls_context = ctx
        server.scheme = "https"
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        base = "https://127.0.0.1:" + str(server.server_port)
        client = ssl.create_default_context(cafile=str(root / "tls-cert.pem"))

        def request(path, data=None, headers=None, method=None):
            raw = json.dumps(data).encode() if data is not None else None
            req = urllib.request.Request(base + path, raw, headers or {}, method=method)
            if raw is not None:
                req.add_header("Content-Type", "application/json")
            try:
                with urllib.request.urlopen(req, context=client) as r:
                    return r.status, r.read(), r.headers
            except urllib.error.HTTPError as e:
                return e.code, e.read(), e.headers

        try:
            assert request("/api/state")[0] == 401
            assert request("/api/files/" + "0" * 32)[0] == 401
            assert request("/api/messages", {"id": "a" * 32, "text": "secret"})[0] == 401
            assert request("/../main.py")[0] == 404
            assert request("/%2e%2e/server.py")[0] == 404
            status, _, headers = request("/api/pair", {"host": server.host_token})
            assert status == 200 and "Secure" in headers["Set-Cookie"] and "HttpOnly" in headers["Set-Cookie"]
            auth = {"Cookie": headers["Set-Cookie"].split(";")[0]}
            assert request("/api/messages", {"id": "a" * 32, "text": "x"}, {**auth, "Origin": "https://evil.example"})[0] == 403
            status, body, _ = request("/api/pair", {"token": server.pair_token})
            pending = json.loads(body)
            assert status == 202
            assert request("/api/pair-status", {"id": pending["pending"], "proof": "wrong"})[0] == 403
            check = {"id": pending["pending"], "proof": pending["proof"]}
            assert request("/api/pair-status", check)[0] == 202
            assert request("/api/approve/" + pending["pending"], {}, auth)[0] == 200
            status, body, headers = request("/api/pair-status", check)
            assert status == 200
            phone = {"Cookie": headers["Set-Cookie"].split(";")[0]}
            assert request("/api/state", headers=phone)[0] == 200
            assert request("/api/disconnect", {}, phone)[0] == 403
            assert request("/api/disconnect", {}, auth)[0] == 200
            assert request("/api/state", headers=phone)[0] == 401
            msg = {"id": "a" * 32, "text": "private"}
            assert request("/api/messages", msg, auth)[0] == 201
            assert request("/api/messages", msg, auth)[0] == 201
            assert len(json.loads(request("/api/state", headers=auth)[1])["messages"]) == 1
            assert request("/api/messages", {**msg, "text": "different"}, auth)[0] == 409

            server.allowed_network = ipaddress.ip_network("192.168.50.0/24")
            server.lan_ip = "192.168.50.1"

            class Peer:
                def __init__(self, address):
                    self.address = address

                def getsockname(self):
                    return (self.address, server.server_port)

            assert server.verify_request(Peer("192.168.50.1"), ("192.168.60.2", 1234)) is False
            assert server.verify_request(Peer("10.0.0.1"), ("192.168.50.2", 1234)) is False
            for _ in range(60):
                assert server.verify_request(Peer("192.168.50.1"), ("192.168.50.2", 1234))
            assert server.verify_request(Peer("192.168.50.1"), ("192.168.50.2", 1234)) is False
            try:
                server.store.upload("large.bin", 4 * 1024**3 + 1, "phone", io.BytesIO())
                raise AssertionError("Oversized file accepted")
            except RequestError as error:
                assert error.status == 413
            assert server.store.reserved_bytes == 0
            print("PASS all security boundary checks")
        finally:
            server.shutdown()
            server.server_close()


if __name__ == "__main__":
    main()
