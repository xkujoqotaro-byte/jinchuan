"""Cloudflare quick & named tunnel manager for accessing 近传 across networks."""

import ctypes
from ctypes import wintypes
import json
import os
import re
import shutil
import subprocess
import threading
import time
from pathlib import Path
from urllib.parse import urlsplit


URL_RE = re.compile(r"https://[a-z0-9-]+\.trycloudflare\.com")
DOMAIN_RE = re.compile(r"^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)+$")


class _BasicLimitInfo(ctypes.Structure):
    _fields_ = [
        ("PerProcessUserTimeLimit", ctypes.c_int64),
        ("PerJobUserTimeLimit", ctypes.c_int64),
        ("LimitFlags", wintypes.DWORD),
        ("MinimumWorkingSetSize", ctypes.c_size_t),
        ("MaximumWorkingSetSize", ctypes.c_size_t),
        ("ActiveProcessLimit", wintypes.DWORD),
        ("Affinity", ctypes.c_size_t),
        ("PriorityClass", wintypes.DWORD),
        ("SchedulingClass", wintypes.DWORD),
    ]


class _IoCounters(ctypes.Structure):
    _fields_ = [
        ("ReadOperationCount", ctypes.c_uint64),
        ("WriteOperationCount", ctypes.c_uint64),
        ("OtherOperationCount", ctypes.c_uint64),
        ("ReadTransferCount", ctypes.c_uint64),
        ("WriteTransferCount", ctypes.c_uint64),
        ("OtherTransferCount", ctypes.c_uint64),
    ]


class _ExtendedLimitInfo(ctypes.Structure):
    _fields_ = [
        ("BasicLimitInformation", _BasicLimitInfo),
        ("IoInfo", _IoCounters),
        ("ProcessMemoryLimit", ctypes.c_size_t),
        ("JobMemoryLimit", ctypes.c_size_t),
        ("PeakProcessMemoryUsed", ctypes.c_size_t),
        ("PeakJobMemoryUsed", ctypes.c_size_t),
    ]


def _create_kill_on_close_job():
    if os.name != "nt":
        return None
    try:
        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel32.CreateJobObjectW.argtypes = [ctypes.c_void_p, wintypes.LPCWSTR]
        kernel32.CreateJobObjectW.restype = wintypes.HANDLE
        kernel32.SetInformationJobObject.argtypes = [wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD]
        kernel32.SetInformationJobObject.restype = wintypes.BOOL
        job = kernel32.CreateJobObjectW(None, None)
        if not job:
            return None
        info = _ExtendedLimitInfo()
        # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE (0x2000)
        info.BasicLimitInformation.LimitFlags = 0x2000
        # JobObjectExtendedLimitInformation = 9
        if not kernel32.SetInformationJobObject(job, 9, ctypes.byref(info), ctypes.sizeof(info)):
            kernel32.CloseHandle(job)
            return None
        return job
    except Exception:
        return None


def _assign_to_job(job, process):
    if not job or os.name != "nt":
        return
    try:
        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        kernel32.AssignProcessToJobObject.argtypes = [wintypes.HANDLE, wintypes.HANDLE]
        kernel32.AssignProcessToJobObject.restype = wintypes.BOOL
        kernel32.AssignProcessToJobObject(job, wintypes.HANDLE(int(process._handle)))
    except Exception:
        pass


def normalize_named_url(raw_url):
    text = (raw_url or "").strip()
    if not text:
        raise ValueError("请输入固定隧道对应的公网域名（例如 https://jinchuan.example.com）")
    if "://" not in text:
        text = "https://" + text
    parsed = urlsplit(text)
    host = (parsed.hostname or "").lower()
    if (parsed.scheme != "https" or not host or parsed.username or parsed.password
            or parsed.port is not None or parsed.query or parsed.fragment
            or parsed.path not in ("", "/") or not DOMAIN_RE.fullmatch(host)):
        raise ValueError("公网域名格式无效，请填写类似 https://jinchuan.example.com 的域名")
    return "https://" + host, host


def classify_error(raw_line, is_named=False):
    lower = (raw_line or "").lower()
    if "429" in lower or "tunnelstore" in lower or "too many requests" in lower:
        return (
            "rate_limit",
            "当前节点触发 Cloudflare 临时限流 (429)。可切换代理节点点重试，或在「隧道设置」配置固定隧道永久免限流。",
        )
    if is_named and ("unauthorized" in lower or "invalid tunnel" in lower or "token" in lower or "authentication" in lower):
        return (
            "config",
            "固定隧道 Token 无效或已被撤销，请在「隧道设置」中检查后重试。",
        )
    if any(k in lower for k in ("no such host", "i/o timeout", "context deadline", "connection refused", "tls:", "eof", "dial tcp")):
        return (
            "network",
            "无法连接 Cloudflare 服务器，请检查网络或代理设置后重试。",
        )
    if raw_line:
        return ("unknown", "外网隧道未能建立：" + raw_line[-120:])
    return ("network", "外网隧道未能建立，请检查网络能否访问 Cloudflare。")


class Tunnel:
    """Runs cloudflared in either Quick Tunnel mode (zero-config, with auto-retry)
    or Named Tunnel mode (user-supplied Cloudflare Tunnel token, zero 429 limits).
    """

    def __init__(self, server, base_dir, data_dir):
        self.server = server
        self.base_dir = Path(base_dir)
        self.data_dir = Path(data_dir)
        self.config_file = self.data_dir / "tunnel-config.json"
        self.lock = threading.Lock()
        self.process = None
        self.url = ""
        self.error = ""
        self.error_code = ""
        self.retrying = False
        self._generation = 0
        self._job = _create_kill_on_close_job()
        self.mode = "quick"
        self.named_url = ""
        self.named_token = ""
        self._load_config()

    def _load_config(self):
        try:
            data = json.loads(self.config_file.read_text(encoding="utf-8"))
            if isinstance(data, dict):
                mode = data.get("mode", "quick")
                self.mode = "named" if mode == "named" else "quick"
                self.named_url = str(data.get("url", "")).strip()
                self.named_token = str(data.get("token", "")).strip()
        except (OSError, ValueError):
            pass

    def _save_config(self):
        self.data_dir.mkdir(parents=True, exist_ok=True)
        payload = {"mode": self.mode, "url": self.named_url, "token": self.named_token}
        tmp = self.config_file.with_suffix(".tmp")
        tmp.write_text(json.dumps(payload, ensure_ascii=False), encoding="utf-8")
        tmp.replace(self.config_file)

    def configure(self, mode, url="", token="", clear_token=False):
        mode = "named" if mode == "named" else "quick"
        clean_url = self.named_url
        clean_token = "" if clear_token else self.named_token
        if mode == "named":
            clean_url, _ = normalize_named_url(url or clean_url)
            supplied = (token or "").strip()
            if supplied:
                if not supplied.isascii() or any(c.isspace() for c in supplied) or len(supplied) < 16 or len(supplied) > 2048:
                    raise ValueError("固定隧道 Token 格式无效，请完整复制 Cloudflare 提供的 Token")
                clean_token = supplied
            if not clean_token:
                raise ValueError("请粘贴 Cloudflare Zero Trust 生成的隧道 Token")
        else:
            if url:
                try:
                    clean_url, _ = normalize_named_url(url)
                except ValueError:
                    pass
            if token and token.strip():
                clean_token = token.strip()
        was_running = False
        with self.lock:
            was_running = self.process is not None
            self.mode = mode
            self.named_url = clean_url
            self.named_token = clean_token
            self.error = ""
            self.error_code = ""
            self._save_config()
        if was_running:
            self.stop()
        return self.status()

    @property
    def active(self):
        return bool(self.url)

    def binary(self):
        candidates = [
            self.base_dir / "cloudflared.exe",
            self.base_dir / "tools" / "cloudflared.exe",
            self.base_dir.parent / "cloudflared.exe",
            self.data_dir.parent / "cloudflared.exe",
            Path("D:\\JinChuan\\cloudflared.exe"),
        ]
        for path in candidates:
            if path.is_file():
                return path
        found = shutil.which("cloudflared")
        return Path(found) if found else None

    def status(self):
        with self.lock:
            return {
                "active": bool(self.url),
                "starting": self.process is not None and not self.url,
                "retrying": self.retrying,
                "url": self.url,
                "error": self.error,
                "errorCode": self.error_code,
                "mode": self.mode,
                "namedUrl": self.named_url,
                "hasToken": bool(self.named_token),
            }

    def start(self):
        with self.lock:
            if self.process is not None:
                return {"ok": True, "url": self.url}
            exe = self.binary()
            if exe is None:
                self.error = "缺少 cloudflared.exe，请把它放在「近传桌面版.exe」同目录"
                self.error_code = "config"
                return {"ok": False, "error": self.error}
            if self.mode == "named" and (not self.named_token or not self.named_url):
                self.error = "固定隧道尚未配置完成，请点击「隧道设置」填入域名与 Token"
                self.error_code = "config"
                return {"ok": False, "error": self.error}
            self._generation += 1
            gen = self._generation
            self.error = ""
            self.error_code = ""
            self.retrying = False
            mode = self.mode
            named_url = self.named_url
            named_token = self.named_token
        threading.Thread(
            target=self._run_loop,
            args=(gen, exe, mode, named_url, named_token),
            daemon=True,
        ).start()
        return {"ok": True, "url": ""}

    def _spawn(self, exe, mode, named_token):
        flags = 0x08000000 if os.name == "nt" else 0
        if mode == "named":
            cmd = [
                str(exe), "tunnel",
                "--no-autoupdate",
                "--protocol", "http2",
                "--loglevel", "info",
                "run", "--token", named_token,
            ]
        else:
            cmd = [
                str(exe), "tunnel",
                "--url", "https://127.0.0.1:" + str(self.server.server_port),
                "--no-tls-verify",
                "--protocol", "http2",
                "--no-autoupdate",
                "--loglevel", "info",
            ]
        proc = subprocess.Popen(
            cmd,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            creationflags=flags,
        )
        _assign_to_job(self._job, proc)
        return proc

    def _run_loop(self, gen, exe, mode, named_url, named_token):
        max_attempts = 1 if mode == "named" else 2
        last_err = ""
        for attempt in range(max_attempts):
            with self.lock:
                if self._generation != gen:
                    return
                self.retrying = attempt > 0
                try:
                    process = self._spawn(exe, mode, named_token)
                except OSError as error:
                    self.process = None
                    self.retrying = False
                    self.error = "启动外网隧道失败：" + str(error)
                    self.error_code = "config"
                    return
                self.process = process

            got_url = False
            last_err = ""
            try:
                for raw in iter(process.stdout.readline, b""):
                    line = raw.decode("utf-8", "replace").strip()
                    if mode == "named":
                        if not got_url and ("registered tunnel connection" in line.lower() or "connection" in line.lower() and "registered" in line.lower()):
                            got_url = True
                            with self.lock:
                                if self.process is process and self._generation == gen:
                                    self.url = named_url
                                    self.retrying = False
                                    self.server.tunnel_url = named_url
                                    self.server.tunnel_host = named_url.split("://", 1)[1]
                    else:
                        match = URL_RE.search(line)
                        if match and not got_url:
                            got_url = True
                            found_url = match.group(0)
                            with self.lock:
                                if self.process is process and self._generation == gen:
                                    self.url = found_url
                                    self.retrying = False
                                    self.server.tunnel_url = found_url
                                    self.server.tunnel_host = found_url.split("://", 1)[1]
                    if "ERR" in line or "failed" in line.lower() or "429" in line:
                        last_err = line[-200:]
            finally:
                try:
                    process.wait(timeout=2)
                except Exception:
                    pass

            with self.lock:
                if self._generation != gen:
                    return
                if self.process is process:
                    self.process = None
                    self.url = ""
                    self.server.tunnel_url = ""
                    self.server.tunnel_host = ""

            if got_url:
                # Tunnel was running and later disconnected; don't silently loop forever
                with self.lock:
                    if self._generation == gen and not self.error:
                        self.retrying = False
                        self.error = "外网隧道已断开，可重新开启。"
                        self.error_code = "network"
                return

            if attempt + 1 < max_attempts:
                with self.lock:
                    if self._generation != gen:
                        return
                    self.retrying = True
                # Brief backoff before automatic retry
                for _ in range(25):
                    time.sleep(0.1)
                    with self.lock:
                        if self._generation != gen:
                            return
                continue

            code, friendly = classify_error(last_err, is_named=(mode == "named"))
            with self.lock:
                if self._generation == gen:
                    self.retrying = False
                    self.error_code = code
                    self.error = friendly

    def stop(self):
        with self.lock:
            self._generation += 1
            process = self.process
            self.process = None
            self.url = ""
            self.retrying = False
            self.server.tunnel_url = ""
            self.server.tunnel_host = ""
            self.error = ""
            self.error_code = ""
        if process is not None:
            try:
                process.terminate()
                process.wait(timeout=5)
            except Exception:
                try:
                    process.kill()
                except Exception:
                    pass
        return {"ok": True}
