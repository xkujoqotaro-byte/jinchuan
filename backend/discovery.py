"""Stealth LAN UDP responder for zero-rescan automatic reconnection."""

import ipaddress
import json
import socket
import threading

DISCOVERY_PORT = 47863


class LanDiscovery:
    """Answers LAN discovery probes that prove knowledge of our cert fingerprint prefix.

    No secrets or tokens are ever transmitted over UDP. The phone still performs
    full SHA-256 certificate pinning and authenticated device-secret reconnect
    over HTTPS after locating the current LAN IP/port.
    """

    def __init__(self, server, port=DISCOVERY_PORT):
        self.server = server
        self.port = port
        self._stop = threading.Event()
        self._sock = None
        self._thread = None

    def start(self):
        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            sock.bind(("0.0.0.0", self.port))
            sock.settimeout(1.0)
        except OSError:
            sock.close()
            return False
        self._sock = sock
        self._thread = threading.Thread(target=self._loop, daemon=True)
        self._thread.start()
        return True

    def stop(self):
        self._stop.set()
        sock = self._sock
        self._sock = None
        if sock is not None:
            try:
                sock.close()
            except OSError:
                pass

    def _loop(self):
        while not self._stop.is_set():
            sock = self._sock
            if sock is None:
                break
            try:
                raw, addr = sock.recvfrom(1024)
            except socket.timeout:
                continue
            except OSError:
                break
            try:
                self._handle(sock, raw, addr)
            except Exception:
                pass

    def _handle(self, sock, raw, addr):
        if not raw or len(raw) > 512:
            return
        source = ipaddress.ip_address(addr[0])
        if not source.is_loopback:
            allowed = self.server.allowed_network
            if allowed is None or source not in allowed:
                return
        data = json.loads(raw.decode("utf-8"))
        if not isinstance(data, dict) or data.get("app") != "jinchuan-discover":
            return
        fp_full = (self.server.fingerprint or "").replace(":", "").upper()
        if len(fp_full) != 64:
            return
        asked = str(data.get("fpPrefix", "")).upper()
        if len(asked) != 16 or asked != fp_full[:16]:
            return
        nonce = str(data.get("nonce", ""))
        if not (8 <= len(nonce) <= 64):
            return
        reply = json.dumps({
            "app": "jinchuan-here",
            "v": 2,
            "nonce": nonce,
            "url": self.server.lan_url,
            "host": socket.gethostname(),
            "fpPrefix": asked,
        }, ensure_ascii=False).encode("utf-8")
        sock.sendto(reply, addr)
