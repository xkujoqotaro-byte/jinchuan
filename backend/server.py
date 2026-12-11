"""Local HTTP server and disk-backed shared file store for 近传."""

import base64
import errno
import hashlib
import hmac
import ipaddress
import json
import re
import secrets
import shutil
import socket
import sqlite3
import struct
import threading
import time
import unicodedata
from http.cookies import CookieError, SimpleCookie
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, quote, unquote, urlsplit

import e2ee


CHUNK_SIZE = 256 * 1024
FILE_ID = re.compile(r"[0-9a-f]{32}")
WEB_TYPES = {
    ".html": "text/html; charset=utf-8",
    ".js": "application/javascript; charset=utf-8",
    ".css": "text/css; charset=utf-8",
    ".svg": "image/svg+xml",
    ".png": "image/png",
    ".ico": "image/x-icon",
    ".woff2": "font/woff2",
}


class RequestError(Exception):
    def __init__(self, status, message):
        self.status = status
        super().__init__(message)


class FileStore:
    def __init__(self, storage_dir):
        root = Path(storage_dir).resolve()
        self.files = root / "files"
        self.staging = root / "staging"
        self.files.mkdir(parents=True, exist_ok=True)
        self.staging.mkdir(parents=True, exist_ok=True)
        self.chat_db = root / "chat.sqlite"
        self.trusted_file = root / "trusted-device.json"
        self.quota_lock = threading.Lock()
        self.reserved_bytes = 0
        with sqlite3.connect(self.chat_db) as db:
            db.execute("CREATE TABLE IF NOT EXISTS messages (id TEXT PRIMARY KEY, text TEXT NOT NULL, source TEXT NOT NULL, created INTEGER NOT NULL)")
        # Interrupted transfers stay invisible. Reclaim abandoned staging data after 1 hour.
        for directory in self.staging.iterdir():
            if not FILE_ID.fullmatch(directory.name) or not directory.is_dir():
                continue
            try:
                modified = max((p.stat().st_mtime for p in directory.iterdir()),
                               default=directory.stat().st_mtime)
                if modified < time.time() - 3600:
                    shutil.rmtree(directory, ignore_errors=True)
            except FileNotFoundError:
                pass

    def list_files(self):
        records = []
        for directory in self.files.iterdir():
            if not FILE_ID.fullmatch(directory.name):
                continue
            try:
                record = json.loads((directory / "metadata.json").read_bytes())
                records.append(record)
            except (FileNotFoundError, NotADirectoryError, ValueError):
                continue
        return sorted(records, key=lambda record: record["created"], reverse=True)

    def list_messages(self):
        with sqlite3.connect(self.chat_db) as db:
            db.row_factory = sqlite3.Row
            return [dict(row) for row in db.execute("SELECT * FROM messages ORDER BY created, id")]

    def send_message(self, data, source):
        if not isinstance(data, dict):
            raise RequestError(400, "消息格式无效")
        text = data.get("text")
        message_id = data.get("id")
        if not isinstance(text, str) or not text.strip() or len(text) > 10000:
            raise RequestError(400, "请输入 1 到 10000 字的消息")
        if not isinstance(message_id, str) or not FILE_ID.fullmatch(message_id):
            raise RequestError(400, "消息编号无效")
        with sqlite3.connect(self.chat_db) as db:
            db.execute("BEGIN IMMEDIATE")
            previous = db.execute("SELECT text, source FROM messages WHERE id = ?", (message_id,)).fetchone()
            if previous and previous != (text, source):
                raise RequestError(409, "消息编号冲突，请重新发送")
            count, used = db.execute("SELECT COUNT(*), COALESCE(SUM(LENGTH(CAST(text AS BLOB))), 0) FROM messages").fetchone()
            if not previous and (count >= 5000 or used + len(text.encode("utf8")) > 4 * 1024**2):
                raise RequestError(507, "文字记录已达到容量上限，请在电脑端清理")
            db.execute("INSERT OR IGNORE INTO messages VALUES (?, ?, ?, ?)",
                       (message_id, text, source, time.time_ns() // 1_000_000))

    def delete_message(self, message_id):
        with sqlite3.connect(self.chat_db) as db:
            cur = db.execute("DELETE FROM messages WHERE id = ?", (message_id,))
            if cur.rowcount == 0:
                raise RequestError(404, "消息不存在或已删除")

    def load_trusted(self):
        try:
            data = json.loads(self.trusted_file.read_text(encoding="utf-8"))
            if (isinstance(data, dict)
                    and isinstance(data.get("deviceId"), str)
                    and isinstance(data.get("secretHash"), str)):
                return data
        except (OSError, ValueError):
            pass
        return None

    def save_trusted(self, record):
        tmp = self.trusted_file.with_suffix(".tmp")
        tmp.write_text(json.dumps(record, ensure_ascii=False), encoding="utf-8")
        tmp.replace(self.trusted_file)

    def clear_trusted(self):
        try:
            self.trusted_file.unlink()
        except FileNotFoundError:
            pass

    def upload(self, name, size, source, stream):
        if size > 4 * 1024**3:
            raise RequestError(413, "单个文件最大支持 4 GB")
        with self.quota_lock:
            stored = sum(record["size"] for record in self.list_files())
            if stored + self.reserved_bytes + size > 10 * 1024**3:
                raise RequestError(507, "共享文件已达到 10 GB 上限，请先移除旧文件")
            if size + self.reserved_bytes + 128 * 1024**2 > shutil.disk_usage(self.staging).free:
                raise RequestError(507, "电脑磁盘剩余空间不足")
            self.reserved_bytes += size
        file_id = secrets.token_hex(16)
        folder = self.staging / file_id
        try:
            folder.mkdir()
            with (folder / "data").open("xb") as dest:
                remaining = size
                while remaining:
                    chunk = stream.read(min(remaining, CHUNK_SIZE))
                    if not chunk:
                        raise RequestError(400, "传输中断，请重新发送")
                    dest.write(chunk)
                    remaining -= len(chunk)
            record = {"id": file_id, "name": name, "size": size,
                      "created": time.time_ns() // 1_000_000, "source": source}
            (folder / "metadata.json").write_text(
                json.dumps(record, ensure_ascii=False), encoding="utf-8")
            folder.rename(self.files / file_id)
            return record
        finally:
            with self.quota_lock:
                self.reserved_bytes -= size
            if folder.exists():
                shutil.rmtree(folder, ignore_errors=True)

    def upload_e2ee(self, name, size, source, key, stream, remaining_box):
        if not isinstance(size, int) or size < 0 or size > 4 * 1024**3:
            raise RequestError(413, "单个文件最大支持 4 GB")
        with self.quota_lock:
            stored = sum(record["size"] for record in self.list_files())
            if stored + self.reserved_bytes + size > 10 * 1024**3:
                raise RequestError(507, "共享文件已达到 10 GB 上限，请先移除旧文件")
            if size + self.reserved_bytes + 128 * 1024**2 > shutil.disk_usage(self.staging).free:
                raise RequestError(507, "电脑磁盘剩余空间不足")
            self.reserved_bytes += size
        file_id = secrets.token_hex(16)
        folder = self.staging / file_id
        try:
            folder.mkdir()
            with (folder / "data").open("xb") as dest:
                try:
                    e2ee.stream_decrypt_file_body(key, stream, remaining_box, size, dest)
                except ValueError as err:
                    raise RequestError(400, str(err)) from None
            record = {"id": file_id, "name": name, "size": size,
                      "created": time.time_ns() // 1_000_000, "source": source}
            (folder / "metadata.json").write_text(
                json.dumps(record, ensure_ascii=False), encoding="utf-8")
            folder.rename(self.files / file_id)
            return record
        finally:
            with self.quota_lock:
                self.reserved_bytes -= size
            if folder.exists():
                shutil.rmtree(folder, ignore_errors=True)

    def open_download(self, file_id):
        folder = self.files / file_id
        try:
            record = json.loads((folder / "metadata.json").read_bytes())
            return record, (folder / "data").open("rb")
        except FileNotFoundError:
            raise RequestError(404, "文件已移除") from None

    def delete(self, file_id):
        folder = self.files / file_id
        tombstone = self.staging / secrets.token_hex(16)
        try:
            folder.rename(tombstone)
        except FileNotFoundError:
            raise RequestError(404, "文件已移除") from None
        except PermissionError:
            raise RequestError(409, "文件正在使用中，请稍后重试") from None
        shutil.rmtree(tombstone, ignore_errors=True)


class TransferServer(ThreadingHTTPServer):
    daemon_threads = True
    request_queue_size = 32
    allow_reuse_address = not hasattr(socket, "SO_EXCLUSIVEADDRUSE")

    def verify_request(self, request, client_address):
        source = ipaddress.ip_address(client_address[0])
        if source.is_loopback:
            return True
        if self.allowed_network is not None:
            sock_ip = request.getsockname()[0]
            lan_ok = source in self.allowed_network and sock_ip == self.lan_ip
            mesh_ok = any(source in net and sock_ip == ip for ip, net in self.extra_interfaces)
            if not (lan_ok or mesh_ok):
                return False
        now = time.monotonic()
        with self.connection_lock:
            if len(self.connections) >= 1024:
                self.connections = {ip: times for ip, times in self.connections.items()
                                    if times and now - times[-1] < 10}
                if client_address[0] not in self.connections and len(self.connections) >= 1024:
                    return False
            recent = [t for t in self.connections.get(client_address[0], []) if now - t < 10]
            if len(recent) >= 60:
                return False
            recent.append(now)
            self.connections[client_address[0]] = recent
        return True

    def process_request(self, request, client_address):
        limit = self.local_slots if loopback(client_address[0]) else self.remote_slots
        if not limit.acquire(blocking=False):
            self.shutdown_request(request)
            return
        try:
            super().process_request(request, client_address)
        except Exception:
            limit.release()
            raise

    def process_request_thread(self, request, client_address):
        limit = self.local_slots if loopback(client_address[0]) else self.remote_slots
        try:
            request.settimeout(5)
            if self.tls_context:
                request = self.tls_context.wrap_socket(request, server_side=True)
        except OSError:
            request.close()
            limit.release()
            return
        try:
            super().process_request_thread(request, client_address)
        finally:
            limit.release()

    def server_bind(self):
        if hasattr(socket, "SO_EXCLUSIVEADDRUSE"):
            self.socket.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        super().server_bind()

    def __init__(self, storage_dir, web_dir, host, port, lan_ip):
        self.store = FileStore(storage_dir)
        self.web_dir = Path(web_dir).resolve()
        self.host_token = secrets.token_urlsafe(32)
        self.pair_token = secrets.token_urlsafe(32)
        self.pair_code = f"{secrets.randbelow(1_000_000):06d}"
        self.sessions = {role: secrets.token_urlsafe(32) for role in ("host", "phone")}
        self.attempts = {}
        self.attempt_lock = threading.Lock()
        self.last_seen = {}
        self.tls_context = None
        self.scheme = "http"
        self.fingerprint = ""
        self.native_mode = False
        self.phone_expires = 0
        self.lan_ip = lan_ip
        self.allowed_network = None
        self.extra_interfaces = []
        self.mesh_url = ""
        self.connections = {}
        self.connection_lock = threading.Lock()
        self.local_slots = threading.BoundedSemaphore(16)
        self.remote_slots = threading.BoundedSemaphore(16)
        self.pending = {}
        self.pair_lock = threading.Lock()
        self.trusted_device = self.store.load_trusted()
        self.active_e2ee_key = self._extract_e2ee_key(self.trusted_device)
        self.reconnect_attempts = {}
        self.used_reconnect_nonces = {}
        self.transfers = {}
        self.transfer_lock = threading.Lock()
        self.tunnel_url = ""
        self.tunnel_host = ""
        self.tunnel = None
        self.discovery = None
        self.data_dir = None
        super().__init__((host, port), TransferHandler)
        address = lan_ip or (host if host != "0.0.0.0" else "127.0.0.1")
        self.lan_url = f"http://{address}:{self.server_port}/"
        self.cookie_name = f"jinchuan_{self.server_port}"

    def check_code(self, addr, value):
        now = time.monotonic()
        with self.attempt_lock:
            attempts, start = self.attempts.get(addr, (0, now))
            if now - start >= 60:
                attempts, start = 0, now
            if attempts >= 8:
                raise RequestError(429, "尝试次数过多，请稍后再试或扫码连接")
            if not safe_equal(value, self.pair_code):
                self.attempts[addr] = (attempts + 1, start)
                raise RequestError(403, "连接码不正确，请核对电脑上的连接码")
            self.attempts.pop(addr, None)

    @staticmethod
    def _extract_e2ee_key(record):
        if not isinstance(record, dict):
            return None
        raw = record.get("e2eeKey")
        if isinstance(raw, str) and raw:
            try:
                key = base64.b64decode(raw, validate=True)
                if len(key) == 32:
                    return key
            except Exception:
                pass
        return None

    def issue_trusted_device(self, name="安卓手机", e2ee_key=None):
        device_id = secrets.token_hex(16)
        device_secret = secrets.token_urlsafe(32)
        now_ms = time.time_ns() // 1_000_000
        record = {
            "deviceId": device_id,
            "secretHash": hashlib.sha256(device_secret.encode("ascii")).hexdigest(),
            "name": name or "安卓手机",
            "pairedAt": now_ms,
            "expiresAt": now_ms + 30 * 86400 * 1000,
        }
        if e2ee_key is not None:
            record["e2eeKey"] = base64.b64encode(e2ee_key).decode("ascii")
        with self.pair_lock:
            self.trusted_device = record
            self.active_e2ee_key = e2ee_key
            self.store.save_trusted(record)
        return device_id, device_secret

    def clear_trusted_device(self):
        self.trusted_device = None
        self.active_e2ee_key = None
        self.used_reconnect_nonces.clear()
        self.store.clear_trusted()

    def verify_trusted_device(self, addr, device_id, device_secret=None, ts=None, nonce=None, proof=None, require_proof=False):
        now = time.monotonic()
        with self.attempt_lock:
            attempts, start = self.reconnect_attempts.get(addr, (0, now))
            if now - start >= 60:
                attempts, start = 0, now
            if attempts >= 8:
                raise RequestError(429, "重连尝试过多，请稍后再试或重新扫码")
            record = self.trusted_device
            now_ms = time.time_ns() // 1_000_000
            ok = False
            if record and isinstance(device_id, str) and device_id.isascii() and now_ms < int(record.get("expiresAt", 0)):
                if proof is not None and ts is not None and nonce is not None:
                    e2ee_key = self._extract_e2ee_key(record)
                    try:
                        ts_int = int(ts)
                    except (TypeError, ValueError):
                        ts_int = 0
                    nonce_s = str(nonce)
                    proof_s = str(proof)
                    self.used_reconnect_nonces = {
                        k: v for k, v in self.used_reconnect_nonces.items() if now - v < 300
                    }
                    if (e2ee_key and abs(int(time.time()) - ts_int) <= 180
                            and 8 <= len(nonce_s) <= 64 and nonce_s not in self.used_reconnect_nonces
                            and hmac.compare_digest(device_id, record["deviceId"])):
                        expected = e2ee.compute_reconnect_proof(e2ee_key, device_id, str(ts_int), nonce_s)
                        if safe_equal(proof_s, expected):
                            self.used_reconnect_nonces[nonce_s] = now
                            ok = True
                elif not require_proof and isinstance(device_secret, str) and device_secret.isascii():
                    digest = hashlib.sha256(device_secret.encode("ascii")).hexdigest()
                    ok = (hmac.compare_digest(device_id, record["deviceId"])
                          and hmac.compare_digest(digest, record["secretHash"]))
            if not ok:
                self.reconnect_attempts[addr] = (attempts + 1, start)
                if require_proof and proof is None:
                    raise RequestError(403, "外网重连必须启用端到端加密证明，请更新手机端近传并重新扫码")
                raise RequestError(401, "设备授权已失效，请重新扫码配对")
            self.reconnect_attempts.pop(addr, None)
        with self.pair_lock:
            if self.trusted_device and self.trusted_device["deviceId"] == device_id:
                self.trusted_device["expiresAt"] = (time.time_ns() // 1_000_000) + 30 * 86400 * 1000
                self.active_e2ee_key = self._extract_e2ee_key(self.trusted_device)
                self.store.save_trusted(self.trusted_device)

    def update_transfer(self, transfer_id, **fields):
        now = time.monotonic()
        with self.transfer_lock:
            item = self.transfers.get(transfer_id)
            if item is None:
                item = {
                    "id": transfer_id,
                    "name": "",
                    "direction": "upload",
                    "transferred": 0,
                    "total": 0,
                    "started": now,
                    "updated": now,
                    "status": "running",
                    "cancel": False,
                }
                self.transfers[transfer_id] = item
            item.update(fields)
            item["updated"] = now

    def is_transfer_cancelled(self, transfer_id):
        with self.transfer_lock:
            item = self.transfers.get(transfer_id)
            return bool(item and item.get("cancel"))

    def cancel_transfer(self, transfer_id):
        with self.transfer_lock:
            item = self.transfers.get(transfer_id)
            if item is not None:
                item["cancel"] = True
                return True
            return False

    def finish_transfer(self, transfer_id, status):
        with self.transfer_lock:
            item = self.transfers.get(transfer_id)
            if item is not None:
                item["status"] = status
                item["updated"] = time.monotonic()

    def list_transfers(self):
        now = time.monotonic()
        with self.transfer_lock:
            # Drop completed entries older than 5 seconds
            stale = [tid for tid, item in self.transfers.items()
                     if item["status"] != "running" and now - item["updated"] > 5]
            for tid in stale:
                self.transfers.pop(tid, None)
            result = []
            for item in self.transfers.values():
                elapsed = max(0.05, now - item["started"])
                speed = int(item["transferred"] / elapsed) if item["status"] == "running" else 0
                result.append({
                    "id": item["id"],
                    "name": item["name"],
                    "direction": item["direction"],
                    "transferred": item["transferred"],
                    "total": item["total"],
                    "speed": speed,
                    "status": item["status"],
                })
            return result


def safe_equal(value, secret):
    return isinstance(value, str) and value.isascii() and hmac.compare_digest(value, secret)


def loopback(host):
    if host == "localhost":
        return True
    try:
        return ipaddress.ip_address(host).is_loopback
    except ValueError:
        return False


class TransferHandler(BaseHTTPRequestHandler):
    server_version = "JinChuan/2"
    sys_version = ""
    timeout = 180

    def log_message(self, *args):
        # A packaged GUI has no console. Avoid recording private filenames.
        pass

    def end_headers(self):
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Referrer-Policy", "no-referrer")
        self.send_header("X-Frame-Options", "DENY")
        self.send_header("Content-Security-Policy", "default-src 'self'; script-src 'self'; "
                         "style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; "
                         "object-src 'none'; frame-ancestors 'none'; base-uri 'none'; "
                         "form-action 'self'")
        super().end_headers()

    def send_json(self, status, value, cookie=None):
        body = json.dumps(value, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        if cookie:
            self.send_header("Set-Cookie", cookie)
        self.end_headers()
        self.wfile.write(body)

    def dispatch(self):
        try:
            self.route()
        except RequestError as exc:
            self.send_json(exc.status, {"error": str(exc)})
        except (socket.timeout, ConnectionError):
            self.close_connection = True
        except OSError as exc:
            if exc.errno == errno.ENOSPC:
                self.send_json(507, {"error": "电脑磁盘空间不足"})
            else:
                self.send_json(500, {"error": "文件读写失败，请检查电脑的保存目录"})

    do_GET = do_POST = do_DELETE = dispatch

    def check_origin(self):
        host_header = self.headers.get("Host", "")
        try:
            target = urlsplit("http://" + host_header)
            hostname = target.hostname or ""
            tunnel_host = self.server.tunnel_host
            # Only numeric addresses, localhost, or the active tunnel host may name this service.
            if hostname != "localhost" and hostname != tunnel_host:
                ipaddress.ip_address(hostname)
            port_ok = (target.port or 80) == self.server.server_port or hostname == tunnel_host
            if not port_ok or target.netloc != host_header:
                raise ValueError()
        except ValueError:
            raise RequestError(403, "请使用电脑显示的连接地址") from None
        origin = self.headers.get("Origin")
        if origin is not None and origin != self.server.scheme + "://" + host_header:
            raise RequestError(403, "请求来源无效")
        if self.command != "GET" and self.headers.get("Sec-Fetch-Site") == "cross-site":
            raise RequestError(403, "请求来源无效")
        return hostname

    def role(self, hostname):
        cookie = SimpleCookie()
        try:
            cookie.load(self.headers.get("Cookie", ""))
        except CookieError:
            pass
        value = cookie.get(self.server.cookie_name)
        if value:
            for role, token in self.server.sessions.items():
                if safe_equal(value.value, token):
                    if role == "host" and not self.local_host(hostname):
                        break
                    if role == "phone" and time.monotonic() >= self.server.phone_expires:
                        break
                    return role
        raise RequestError(401, "请先连接电脑")

    def is_tunnel_request(self, hostname):
        return bool(self.server.tunnel_host and hostname == self.server.tunnel_host) or bool(
            self.headers.get("CF-Connecting-IP") or self.headers.get("CF-Ray")
        )

    def local_host(self, hostname):
        if self.headers.get("CF-Connecting-IP") or self.headers.get("CF-Ray"):
            return False
        return loopback(hostname) and loopback(self.client_address[0])

    def require_phone_e2ee(self, hostname, role, query_e2ee=False):
        if role != "phone":
            return None
        wants = self.headers.get("X-JC-E2EE") == "1" or query_e2ee
        is_tunnel = self.is_tunnel_request(hostname)
        if is_tunnel and not wants:
            raise RequestError(403, "外网传输必须启用端到端加密，请更新手机端近传并重新扫码")
        if wants or is_tunnel:
            key = self.server.active_e2ee_key
            if not key:
                raise RequestError(403, "端到端加密密钥未就绪，请重新扫码配对")
            return key
        return None

    def content_length(self):
        lengths = self.headers.get_all("Content-Length", [])
        if self.headers.get("Transfer-Encoding"):
            raise RequestError(400, "不支持此传输方式")
        if len(lengths) != 1 or not re.fullmatch(r"[0-9]{1,20}", lengths[0]):
            raise RequestError(411, "缺少有效的文件长度")
        return int(lengths[0])

    def pair(self, hostname):
        if self.headers.get_content_type() != "application/json":
            raise RequestError(415, "连接请求格式有误")
        length = self.content_length()
        if length > 2048:
            raise RequestError(413, "连接请求过大")
        try:
            data = json.loads(self.rfile.read(length))
            if not isinstance(data, dict):
                raise ValueError()
        except (UnicodeError, ValueError):
            raise RequestError(400, "连接请求格式有误") from None
        role = "phone"
        salt_secret = self.server.pair_token
        if "host" in data:
            if not self.local_host(hostname) or not safe_equal(data["host"], self.server.host_token):
                raise RequestError(403, "电脑连接已失效，请重新打开程序")
            role = "host"
        elif "token" in data:
            if not safe_equal(data["token"], self.server.pair_token):
                raise RequestError(403, "二维码已失效，请扫描电脑上的二维码")
            salt_secret = self.server.pair_token
        else:
            self.server.check_code(self.client_address[0], data.get("code"))
            salt_secret = self.server.pair_code
        if role == "phone":
            is_tunnel = self.is_tunnel_request(hostname)
            client_pub_b64 = data.get("clientPubKey")
            if is_tunnel and not client_pub_b64:
                raise RequestError(403, "外网配对必须启用端到端加密，请更新手机端近传")
            raw_name = data.get("deviceName", "")
            if not isinstance(raw_name, str):
                raw_name = ""
            clean_name = "".join(c for c in raw_name.strip() if unicodedata.category(c) not in ("Cc", "Cf"))[:40]
            request_id = secrets.token_hex(16)
            proof = secrets.token_urlsafe(32)
            e2ee_key = None
            server_pub_b64 = ""
            sas_code = request_id[:6].upper()
            if client_pub_b64:
                try:
                    priv_h, pub_h_der = e2ee.generate_ecdh_keypair()
                    e2ee_key, peer_pub_der = e2ee.derive_session_key(priv_h, str(client_pub_b64), salt_secret)
                    sas_code = e2ee.compute_sas_code(pub_h_der, peer_pub_der, request_id)
                    server_pub_b64 = base64.b64encode(pub_h_der).decode("ascii")
                except ValueError as err:
                    raise RequestError(400, str(err)) from None
            with self.server.pair_lock:
                self.server.pending = {key: item for key, item in self.server.pending.items()
                                       if time.monotonic() - item["time"] < 120}
                if len(self.server.pending) >= 10:
                    raise RequestError(429, "连接请求过多，请稍后重试")
                self.server.pending[request_id] = dict(
                    proof=proof, ip=self.client_address[0],
                    name=clean_name or "安卓手机", time=time.monotonic(), approved=False,
                    e2ee_key=e2ee_key, sas=sas_code,
                )
            resp = {"pending": request_id, "proof": proof, "sas": sas_code}
            if server_pub_b64:
                resp["serverPubKey"] = server_pub_b64
            return self.send_json(202, resp)
        cookie = self.session_cookie(role)
        self.send_json(200, {"role": role}, cookie)

    def reconnect(self, hostname):
        if self.headers.get_content_type() != "application/json":
            raise RequestError(415, "重连请求格式有误")
        length = self.content_length()
        if length > 2048:
            raise RequestError(413, "请求过长")
        try:
            data = json.loads(self.rfile.read(length))
            if not isinstance(data, dict):
                raise ValueError()
        except (UnicodeError, ValueError):
            raise RequestError(400, "重连请求格式有误") from None
        self.server.verify_trusted_device(
            self.client_address[0],
            data.get("deviceId"),
            device_secret=data.get("deviceSecret"),
            ts=data.get("ts"),
            nonce=data.get("nonce"),
            proof=data.get("proof"),
            require_proof=self.is_tunnel_request(hostname),
        )
        with self.server.pair_lock:
            self.server.phone_expires = time.monotonic() + 8 * 3600
            cookie = self.session_cookie("phone")
            has_e2ee = bool(self.server.active_e2ee_key)
        self.send_json(200, {"role": "phone", "computerName": socket.gethostname(), "e2ee": has_e2ee}, cookie)

    def session_cookie(self, role):
        cookie = (f"{self.server.cookie_name}={self.server.sessions[role]}; "
                  "Path=/; HttpOnly; SameSite=Strict")
        return cookie + ("; Secure" if self.server.scheme == "https" else "")

    def route(self):
        hostname = self.check_origin()
        try:
            url = urlsplit(self.path)
        except ValueError:
            raise RequestError(400, "地址格式无效") from None
        if self.command == "POST" and url.path == "/api/pair":
            return self.pair(hostname)
        if self.command == "POST" and url.path == "/api/reconnect":
            return self.reconnect(hostname)
        if self.command == "POST" and url.path == "/api/pair-status":
            length = self.content_length()
            if length > 1024:
                raise RequestError(413, "请求过长")
            try:
                data = json.loads(self.rfile.read(length))
                with self.server.pair_lock:
                    item = self.server.pending.get(data["id"])
                    if not item or time.monotonic() - item["time"] > 120 or not safe_equal(data["proof"], item["proof"]):
                        raise RequestError(403, "连接请求已过期，请重新扫码")
                    if not item["approved"]:
                        return self.send_json(202, {"waiting": True})
                    cookie = self.session_cookie("phone")
                    self.server.phone_expires = time.monotonic() + 8 * 3600
                    device_name = item.get("name") or "安卓手机"
                    e2ee_key = item.get("e2ee_key")
                    del self.server.pending[data["id"]]
                device_id, device_secret = self.server.issue_trusted_device(device_name, e2ee_key=e2ee_key)
                return self.send_json(200, {
                    "role": "phone",
                    "deviceId": device_id,
                    "deviceSecret": device_secret,
                    "computerName": socket.gethostname(),
                    "e2ee": bool(e2ee_key),
                }, cookie)
            except (ValueError, KeyError, TypeError):
                raise RequestError(400, "连接请求格式无效") from None
        if not url.path.startswith("/api/"):
            if self.server.native_mode:
                raise RequestError(404, "请使用近传独立客户端连接")
            if self.command != "GET":
                raise RequestError(405, "请求方式无效")
            return self.static(url.path)

        role = self.role(hostname)
        if self.command == "POST" and url.path == "/api/clear-messages":
            if role != "host":
                raise RequestError(403, "请在电脑上清理文字记录")
            with sqlite3.connect(self.server.store.chat_db) as db:
                db.execute("DELETE FROM messages")
            return self.send_json(200, {"ok": True})
        if self.command == "POST" and url.path == "/api/tunnel":
            if role != "host":
                raise RequestError(403, "请在电脑上操作")
            length = self.content_length()
            if length > 1024:
                raise RequestError(413, "请求过长")
            try:
                data = json.loads(self.rfile.read(length) or b"{}")
            except (ValueError, UnicodeError):
                raise RequestError(400, "请求格式无效") from None
            if self.server.tunnel is None:
                raise RequestError(500, "外网组件未加载")
            action = data.get("action")
            if action == "start":
                return self.send_json(200, self.server.tunnel.start())
            if action == "stop":
                return self.send_json(200, self.server.tunnel.stop())
            raise RequestError(400, "无效操作")
        if self.command == "POST" and url.path == "/api/tunnel/config":
            if role != "host":
                raise RequestError(403, "请在电脑上操作")
            length = self.content_length()
            if length > 8192:
                raise RequestError(413, "配置数据过长")
            try:
                data = json.loads(self.rfile.read(length) or b"{}")
                if not isinstance(data, dict):
                    raise ValueError("请求格式无效")
            except (ValueError, UnicodeError):
                raise RequestError(400, "配置格式无效") from None
            if self.server.tunnel is None:
                raise RequestError(500, "外网组件未加载")
            try:
                status = self.server.tunnel.configure(
                    data.get("mode", "quick"),
                    data.get("url", ""),
                    data.get("token", ""),
                    bool(data.get("clearToken", False)),
                )
            except ValueError as err:
                raise RequestError(400, str(err)) from None
            return self.send_json(200, status)
        if self.command == "GET" and url.path == "/api/qr.bmp":
            if role != "host":
                raise RequestError(403, "请在电脑端配对")
            import qrcode
            mode_param = parse_qs(url.query).get("mode", [""])[0]
            if mode_param == "mesh" and self.server.mesh_url:
                config = ("jinchuan://pair?address=" + quote(self.server.mesh_url, safe="") +
                          "&fingerprint=" + self.server.fingerprint.replace(":", "") +
                          "&token=" + self.server.pair_token)
            elif self.server.tunnel_url:
                config = ("jinchuan://pair?address=" + quote(self.server.tunnel_url, safe="") +
                          "&tls=cloudflare&token=" + self.server.pair_token)
            else:
                config = ("jinchuan://pair?address=" + quote(self.server.lan_url, safe="") +
                          "&fingerprint=" + self.server.fingerprint.replace(":", "") +
                          "&token=" + self.server.pair_token)
            qr = qrcode.QRCode(border=4)
            qr.add_data(config)
            qr.make(fit=True)
            matrix = qr.get_matrix()
            width = len(matrix) * 4
            stride = (width * 3 + 3) & ~3
            pixels = bytearray()
            for row in reversed(matrix):
                line = b"".join((b"\x00"*3 if value else b"\xff"*3)*4 for value in row)
                line += b"\x00"*(stride-len(line))
                pixels.extend(line*4)
            header = b"BM" + struct.pack("<IHHI",54+len(pixels),0,0,54)
            header += struct.pack("<IiiHHIIiiII",40,width,width,1,24,0,len(pixels),0,0,0,0)
            body = header + pixels
            self.send_response(200)
            self.send_header("Content-Type","image/bmp")
            self.send_header("Content-Length",str(len(body)))
            self.end_headers()
            return self.wfile.write(body)
        if self.command == "POST" and url.path.startswith("/api/approve/"):
            if role != "host":
                raise RequestError(403, "请在电脑上确认")
            request_id = url.path.rsplit("/", 1)[-1]
            with self.server.pair_lock:
                item = self.server.pending.get(request_id)
                if not item or time.monotonic() - item["time"] > 120:
                    raise RequestError(404, "连接请求已过期")
                item["approved"] = True
            return self.send_json(200, {"ok": True})
        if self.command == "POST" and url.path.startswith("/api/reject/"):
            if role != "host":
                raise RequestError(403, "请在电脑上确认")
            request_id = url.path.rsplit("/", 1)[-1]
            with self.server.pair_lock:
                self.server.pending.pop(request_id, None)
            return self.send_json(200, {"ok": True})
        if self.command == "POST" and url.path == "/api/disconnect":
            if role != "host":
                raise RequestError(403, "请在电脑上操作")
            with self.server.pair_lock:
                self.server.sessions["phone"] = secrets.token_urlsafe(32)
                self.server.phone_expires = 0
                self.server.pair_token = secrets.token_urlsafe(32)
                self.server.pair_code = f"{secrets.randbelow(1_000_000):06d}"
                self.server.pending.clear()
                self.server.last_seen.pop("phone", None)
                self.server.clear_trusted_device()
            return self.send_json(200, {"ok": True})
        if self.command == "POST" and url.path == "/api/shutdown":
            if role != "host":
                raise RequestError(403, "请在电脑上操作")
            if self.server.tunnel is not None:
                self.server.tunnel.stop()
            if self.server.discovery is not None:
                self.server.discovery.stop()
            if self.server.data_dir is not None:
                for fname in ("desktop-session.txt", "native-pipe.json"):
                    try:
                        (Path(self.server.data_dir) / fname).unlink(missing_ok=True)
                    except OSError:
                        pass
            self.send_json(200, {"ok": True})
            threading.Thread(target=self.server.shutdown, daemon=True).start()
            return
        if self.command == "GET" and url.path == "/api/transfers":
            if role != "host":
                raise RequestError(403, "请在电脑上查看")
            return self.send_json(200, {"transfers": self.server.list_transfers()})
        cancel_match = re.fullmatch(r"/api/transfers/([0-9A-Za-z_-]{1,64})/cancel", url.path)
        if cancel_match and self.command == "POST":
            if role != "host":
                raise RequestError(403, "请在电脑上操作")
            self.server.cancel_transfer(cancel_match.group(1))
            return self.send_json(200, {"ok": True})
        if self.command == "GET" and url.path == "/api/state":
            e2ee_key = self.require_phone_e2ee(hostname, role)
            self.server.last_seen[role] = time.monotonic()
            peer = "phone" if role == "host" else "host"
            state = {"role": role, "files": self.server.store.list_files(),
                     "messages": self.server.store.list_messages(),
                     "nativeMode": self.server.native_mode,
                     "computerName": socket.gethostname(),
                     "e2eeActive": bool(self.server.active_e2ee_key),
                     "peerOnline": time.monotonic() - self.server.last_seen.get(peer, 0) < 12}
            if role == "host":
                with self.server.pair_lock:
                    state["pending"] = [{
                        "id": key,
                        "ip": item["ip"],
                        "name": item.get("name", "安卓手机"),
                        "sas": item.get("sas", key[:6].upper()),
                        "e2ee": bool(item.get("e2ee_key")),
                    } for key, item in self.server.pending.items()
                        if not item["approved"] and time.monotonic() - item["time"] < 120]
                    td = self.server.trusted_device
                    state["trustedDevice"] = (
                        {"name": td.get("name", "安卓手机"), "pairedAt": td.get("pairedAt", 0), "e2ee": bool(self.server.active_e2ee_key)}
                        if td else None
                    )
                state["fingerprint"] = self.server.fingerprint
                state["transfers"] = self.server.list_transfers()
                state.update(pairCode=self.server.pair_code, pairToken=self.server.pair_token,
                             lanUrl=self.server.lan_url,
                             meshUrl=self.server.mesh_url,
                             serverPort=self.server.server_port,
                             pairUrl=self.server.lan_url + "#pair=" + self.server.pair_token,
                             tunnel=self.server.tunnel.status() if self.server.tunnel else
                             {"active": False, "starting": False, "retrying": False, "url": "", "error": "",
                              "errorCode": "", "mode": "quick", "namedUrl": "", "hasToken": False})
                return self.send_json(200, state)
            if e2ee_key is not None:
                return self.send_json(200, e2ee.encrypt_json(e2ee_key, state, b"state"))
            return self.send_json(200, state)
        if self.command == "POST" and url.path == "/api/messages":
            e2ee_key = self.require_phone_e2ee(hostname, role)
            length = self.content_length()
            if length > 128000:
                raise RequestError(413, "消息过长")
            try:
                data = json.loads(self.rfile.read(length))
            except (ValueError, UnicodeError):
                raise RequestError(400, "消息格式无效") from None
            if e2ee_key is not None:
                try:
                    data = e2ee.decrypt_json(e2ee_key, data, b"msg")
                except ValueError as err:
                    raise RequestError(400, str(err)) from None
            self.server.store.send_message(data, role)
            return self.send_json(201, {"ok": True})
        msg_match = re.fullmatch(r"/api/messages/([0-9a-f]{32})", url.path)
        if msg_match and self.command == "DELETE":
            self.server.store.delete_message(msg_match.group(1))
            return self.send_json(200, {"ok": True})
        if self.command == "POST" and url.path == "/api/upload":
            qs = parse_qs(url.query)
            query_e2ee = qs.get("e2ee", [""])[0] == "1"
            e2ee_key = self.require_phone_e2ee(hostname, role, query_e2ee=query_e2ee)
            if e2ee_key is not None:
                wire_len = self.content_length()
                remaining_box = [wire_len]
                try:
                    meta = e2ee.read_encrypted_file_meta(e2ee_key, self.rfile, remaining_box)
                except ValueError as err:
                    raise RequestError(400, str(err)) from None
                name = str(meta.get("name", ""))
                name = name.replace(chr(92), "/").rsplit("/", 1)[-1]
                name = "".join(c for c in name if unicodedata.category(c) not in ("Cc", "Cf"))
                if name in ("", ".", "..") or len(name) > 255:
                    raise RequestError(400, "文件名无效或过长")
                plain_size = meta.get("size")
                if not isinstance(plain_size, int) or isinstance(plain_size, bool) or plain_size < 0:
                    raise RequestError(400, "文件大小无效")
                record = self.server.store.upload_e2ee(name, plain_size, role, e2ee_key, self.rfile, remaining_box)
                return self.send_json(201, e2ee.encrypt_json(e2ee_key, record, b"upload"))
            name = qs.get("name", [""])[0]
            name = name.replace(chr(92), "/").rsplit("/", 1)[-1]
            name = "".join(c for c in name if unicodedata.category(c) not in ("Cc", "Cf"))
            if name in ("", ".", "..") or len(name) > 255:
                raise RequestError(400, "文件名无效或过长")
            record = self.server.store.upload(name, self.content_length(), role, self.rfile)
            return self.send_json(201, record)
        match = re.fullmatch(r"/api/files/([0-9a-f]{32})", url.path)
        if match and self.command == "GET":
            e2ee_key = self.require_phone_e2ee(hostname, role)
            return self.download(match.group(1), url.query == "preview=1", e2ee_key=e2ee_key)
        if match and self.command == "DELETE":
            self.server.store.delete(match.group(1))
            return self.send_json(200, {"ok": True})
        raise RequestError(404, "找不到请求的资源")

    def static(self, url_path):
        name = unquote(url_path).lstrip("/") or "index.html"
        if any(c in name for c in (chr(0), chr(92), ":")):
            raise RequestError(404, "找不到页面")
        path = (self.server.web_dir / name).resolve()
        if (self.server.web_dir not in path.parents or path.suffix not in WEB_TYPES
                or not path.is_file()):
            raise RequestError(404, "找不到页面")
        body = path.read_bytes()
        self.send_response(200)
        self.send_header("Content-Type", WEB_TYPES[path.suffix])
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def download(self, file_id, preview=False, e2ee_key=None):
        record, stream = self.server.store.open_download(file_id)
        with stream:
            mime = "application/octet-stream"
            if preview:
                head = stream.read(16)
                stream.seek(0)
                if head.startswith(b"\x89PNG\r\n\x1a\n"):
                    mime = "image/png"
                elif head.startswith(b"\xff\xd8\xff"):
                    mime = "image/jpeg"
                elif head.startswith((b"GIF87a", b"GIF89a")):
                    mime = "image/gif"
                elif head[:4] == b"RIFF" and head[8:12] == b"WEBP":
                    mime = "image/webp"
                elif head.startswith(b"BM"):
                    mime = "image/bmp"
                else:
                    raise RequestError(415, "此图片格式请下载查看")
            if e2ee_key is not None:
                meta = {"name": record["name"], "size": record["size"], "mime": mime}
                header_bytes, meta_plain_len = e2ee.build_encrypted_file_header(e2ee_key, meta)
                wire_len = e2ee.calc_encrypted_stream_length(meta_plain_len, record["size"])
                self.send_response(200)
                self.send_header("Content-Type", "application/octet-stream")
                self.send_header("Content-Disposition", 'attachment; filename="encrypted.bin"')
                self.send_header("X-JC-E2EE", "1")
                self.send_header("Content-Length", str(wire_len))
                self.end_headers()
                self.wfile.write(header_bytes)
                e2ee.stream_encrypt_file_body(e2ee_key, stream, record["size"], self.wfile)
                return
            self.send_response(200)
            self.send_header("Content-Type", mime)
            disposition = "inline" if preview else "attachment"
            self.send_header("Content-Disposition", disposition + "; filename*=UTF-8''" +
                             quote(record["name"], safe=""))
            self.send_header("Content-Length", str(record["size"]))
            self.end_headers()
            shutil.copyfileobj(stream, self.wfile, length=CHUNK_SIZE)


def create_server(storage_dir, web_dir, host="0.0.0.0", port=0, lan_ip=None):
    return TransferServer(storage_dir, web_dir, host, port, lan_ip)
