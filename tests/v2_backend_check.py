"""Verification suite for JinChuan v2 backend features (reconnect, discovery, pipes, tunnel)."""

import json
import os
import re
import socket
import ssl
import struct
import subprocess
import sys
import tempfile
import threading
import urllib.error
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "backend"))

from discovery import LanDiscovery
from server import create_server
from tls import create_context
from tunnel import classify_error, normalize_named_url, _create_kill_on_close_job


def http_req(base, ctx, path, data=None, headers=None, method=None):
    raw = json.dumps(data).encode("utf-8") if data is not None else None
    req = urllib.request.Request(base + path, raw, headers or {}, method=method)
    if raw is not None:
        req.add_header("Content-Type", "application/json")
    try:
        with urllib.request.urlopen(req, context=ctx) as resp:
            return resp.status, resp.read(), resp.headers
    except urllib.error.HTTPError as err:
        return err.code, err.read(), err.headers


def main():
    if os.name == "nt":
        job = _create_kill_on_close_job()
        assert job, "Windows Job Object creation failed"
        import ctypes
        ctypes.WinDLL("kernel32").CloseHandle(ctypes.c_void_p(job))
        print("PASS Windows Job Object (KILL_ON_JOB_CLOSE)")

    code, msg = classify_error("quick tunnel provisioning failed with status 429: [10000] Tunnelstore request failed")
    assert code == "rate_limit" and "429" in msg
    assert normalize_named_url("jinchuan.example.com/") == ("https://jinchuan.example.com", "jinchuan.example.com")
    print("PASS tunnel 429 diagnostics and named URL validation")

    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp).resolve()
        store = root / "Transfers"
        ctx, fp = create_context(root, "127.0.0.1")

        srv1 = create_server(store, root / "web", host="127.0.0.1")
        srv1.tls_context = ctx
        srv1.scheme = "https"
        srv1.lan_url = f"https://127.0.0.1:{srv1.server_port}/"
        srv1.fingerprint = fp
        threading.Thread(target=srv1.serve_forever, daemon=True).start()
        base1 = f"https://127.0.0.1:{srv1.server_port}"
        client = ssl.create_default_context(cafile=str(root / "tls-cert.pem"))

        try:
            st, _, hdrs = http_req(base1, client, "/api/pair", {"host": srv1.host_token})
            assert st == 200
            host_auth = {"Cookie": hdrs["Set-Cookie"].split(";")[0]}

            st, body, _ = http_req(base1, client, "/api/pair", {"token": srv1.pair_token, "deviceName": "Test Phone"})
            assert st == 202
            pend = json.loads(body)
            assert http_req(base1, client, "/api/approve/" + pend["pending"], {}, host_auth)[0] == 200
            st, body, _ = http_req(base1, client, "/api/pair-status", {"id": pend["pending"], "proof": pend["proof"]})
            assert st == 200
            paired = json.loads(body)
            device_id = paired["deviceId"]
            device_secret = paired["deviceSecret"]
        finally:
            srv1.shutdown()
            srv1.server_close()

        srv2 = create_server(store, root / "web", host="127.0.0.1")
        srv2.tls_context = ctx
        srv2.scheme = "https"
        srv2.lan_url = f"https://127.0.0.1:{srv2.server_port}/"
        srv2.fingerprint = fp
        disc = LanDiscovery(srv2, port=47899)
        assert disc.start()
        threading.Thread(target=srv2.serve_forever, daemon=True).start()
        base2 = f"https://127.0.0.1:{srv2.server_port}"

        try:
            probe_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
            probe_sock.settimeout(0.4)
            wrong = json.dumps({"app": "jinchuan-discover", "v": 2, "fpPrefix": "0" * 16, "nonce": "abcd1234"}).encode()
            probe_sock.sendto(wrong, ("127.0.0.1", 47899))
            try:
                probe_sock.recvfrom(1024)
                raise AssertionError("Discovery replied to wrong fingerprint prefix!")
            except socket.timeout:
                pass
            good = json.dumps({"app": "jinchuan-discover", "v": 2, "fpPrefix": fp.replace(":", "")[:16], "nonce": "nonce9876"}).encode()
            probe_sock.sendto(good, ("127.0.0.1", 47899))
            reply = json.loads(probe_sock.recvfrom(1024)[0].decode("utf-8"))
            assert reply["app"] == "jinchuan-here" and reply["url"] == srv2.lan_url
            probe_sock.close()
            print("PASS stealth LAN UDP discovery")

            st, _, hdrs = http_req(base2, client, "/api/reconnect", {"deviceId": device_id, "deviceSecret": device_secret})
            assert st == 200
            phone_auth = {"Cookie": hdrs["Set-Cookie"].split(";")[0]}
            assert http_req(base2, client, "/api/state", headers=phone_auth)[0] == 200
            print("PASS trusted device auto-reconnect across restart")

            if os.name == "nt":
                from native_pipe import start_bridge
                who = subprocess.run(["whoami", "/user", "/fo", "csv", "/nh"], capture_output=True, check=True)
                sid = re.search(rb"S-1-5-[0-9-]+", who.stdout).group().decode("ascii")
                start_bridge(srv2, root, sid)
                pipe_cfg = json.loads((root / "native-pipe.json").read_text(encoding="utf-8"))
                errors = []

                def pipe_call():
                    try:
                        payload = json.dumps({"token": pipe_cfg["token"], "path": "/api/state", "method": "GET"}).encode("utf-8")
                        with open(r"\\.\pipe\\" + pipe_cfg["pipe"], "r+b", buffering=0) as pf:
                            pf.write(struct.pack("<I", len(payload)) + payload)
                            pf.flush()
                            length = struct.unpack("<I", pf.read(4))[0]
                            raw = pf.read(length)
                        assert "data" in json.loads(raw.decode("utf-8"))
                    except Exception as err:
                        errors.append(err)

                threads = [threading.Thread(target=pipe_call) for _ in range(8)]
                for t in threads:
                    t.start()
                for t in threads:
                    t.join(timeout=10)
                assert not errors, f"Concurrent pipe errors: {errors}"
                print("PASS 8x concurrent NamedPipe calls")
        finally:
            disc.stop()
            srv2.shutdown()
            srv2.server_close()

    print("ALL V2 BACKEND CHECKS PASSED!")


if __name__ == "__main__":
    main()
