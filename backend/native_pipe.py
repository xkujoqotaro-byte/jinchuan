"""Authenticated, current-user-only concurrent Windows pipe for the native desktop UI."""
import base64
import ctypes
from ctypes import wintypes
import hmac
import http.client
import json
import os
import secrets
import ssl
import struct
import threading
import time

kernel = ctypes.WinDLL("kernel32", use_last_error=True)
advapi = ctypes.WinDLL("advapi32", use_last_error=True)
kernel.CreateNamedPipeW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, wintypes.DWORD, wintypes.DWORD,
                                   wintypes.DWORD, wintypes.DWORD, wintypes.DWORD, ctypes.c_void_p]
kernel.CreateNamedPipeW.restype = wintypes.HANDLE
kernel.ConnectNamedPipe.argtypes = [wintypes.HANDLE, ctypes.c_void_p]
kernel.ReadFile.argtypes = [wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD), ctypes.c_void_p]
kernel.WriteFile.argtypes = kernel.ReadFile.argtypes
kernel.FlushFileBuffers.argtypes = [wintypes.HANDLE]
kernel.DisconnectNamedPipe.argtypes = [wintypes.HANDLE]
kernel.CloseHandle.argtypes = [wintypes.HANDLE]
kernel.LocalFree.argtypes = [ctypes.c_void_p]
advapi.ConvertStringSecurityDescriptorToSecurityDescriptorW.argtypes = [wintypes.LPCWSTR, wintypes.DWORD, ctypes.POINTER(ctypes.c_void_p), ctypes.c_void_p]

MAX_PIPE_INSTANCES = 16


class SecurityAttributes(ctypes.Structure):
    _fields_ = [("length", wintypes.DWORD), ("descriptor", ctypes.c_void_p), ("inherit", wintypes.BOOL)]


def read_exact(handle, count):
    result = bytearray()
    while len(result) < count:
        buffer = ctypes.create_string_buffer(count - len(result))
        read = wintypes.DWORD()
        if not kernel.ReadFile(handle, buffer, len(buffer), ctypes.byref(read), None) or read.value == 0:
            raise OSError("Pipe disconnected")
        result.extend(buffer.raw[:read.value])
    return bytes(result)


def write_all(handle, data):
    offset = 0
    while offset < len(data):
        chunk = data[offset:offset + 262144]
        written = wintypes.DWORD()
        if not kernel.WriteFile(handle, chunk, len(chunk), ctypes.byref(written), None) or not written.value:
            raise OSError("Pipe disconnected")
        offset += written.value


class _ProgressReader:
    """File-like wrapper that reports upload progress and honors cancellation."""

    def __init__(self, stream, server, transfer_id, total, name):
        self._stream = stream
        self._server = server
        self._id = transfer_id
        self._total = total
        self._done = 0
        if transfer_id:
            server.update_transfer(transfer_id, name=name, direction="upload",
                                   transferred=0, total=total, status="running")

    def read(self, size=-1):
        if self._id and self._server.is_transfer_cancelled(self._id):
            raise ValueError("已取消传输")
        want = 262144 if (size is None or size < 0 or size > 262144) else size
        data = self._stream.read(want)
        if data and self._id:
            self._done += len(data)
            self._server.update_transfer(self._id, transferred=self._done)
        return data

    def close(self):
        self._stream.close()


def start_bridge(server, data_dir, sid):
    name = "JinChuan-" + secrets.token_hex(24)
    token = secrets.token_urlsafe(32)
    descriptor = ctypes.c_void_p()
    if not advapi.ConvertStringSecurityDescriptorToSecurityDescriptorW(
            "D:P(A;;GA;;;" + sid + ")", 1, ctypes.byref(descriptor), None):
        raise ctypes.WinError(ctypes.get_last_error())
    attributes = SecurityAttributes(ctypes.sizeof(SecurityAttributes), descriptor, False)
    context = ssl.create_default_context(cafile=str(data_dir / "tls-cert.pem"))
    slots = threading.BoundedSemaphore(MAX_PIPE_INSTANCES)

    def create_pipe(first_instance=False):
        # Byte-mode multi-instance pipe. Reject remote clients even if someone learns the name.
        # PIPE_ACCESS_DUPLEX (3) | optional FILE_FLAG_FIRST_PIPE_INSTANCE (0x80000)
        # PIPE_REJECT_REMOTE_CLIENTS (8 in pipe mode), nMaxInstances=255 (concurrency capped by slots)
        open_mode = 3 | (0x80000 if first_instance else 0)
        handle = kernel.CreateNamedPipeW(
            "\\\\.\\pipe\\" + name,
            open_mode,
            8,
            255,
            65536,
            65536,
            0,
            ctypes.byref(attributes),
        )
        if handle == ctypes.c_void_p(-1).value:
            raise ctypes.WinError(ctypes.get_last_error())
        return handle

    def forward(request):
        if not hmac.compare_digest(str(request.get("token", "")), token):
            raise ValueError("本机连接验证失败")
        path = request["path"]
        if not path.startswith("/api/") or "\r" in path or "\n" in path:
            raise ValueError("无效请求")
        headers = {"Cookie": server.cookie_name + "=" + server.sessions["host"],
                   "Content-Type": "application/json"}
        body = base64.b64decode(request.get("body") or "")
        transfer_id = str(request.get("transferId") or "")
        is_transfer = bool(request.get("upload") or request.get("download"))
        source = None
        # Transfers use a generous per-chunk idle timeout so huge files never spuriously fail.
        connection = http.client.HTTPSConnection(
            "127.0.0.1", server.server_port, context=context,
            timeout=600 if is_transfer else 90,
        )
        try:
            if request.get("upload"):
                raw_file = open(request["upload"], "rb")
                file_size = os.fstat(raw_file.fileno()).st_size
                source = _ProgressReader(
                    raw_file, server, transfer_id, file_size, os.path.basename(request["upload"])
                )
                body = source
                headers["Content-Length"] = str(file_size)
                headers["Content-Type"] = "application/octet-stream"
            connection.request(request["method"], path, body=body, headers=headers)
            response = connection.getresponse()
            if response.status >= 400:
                raw_err = response.read()
                try:
                    msg = json.loads(raw_err).get("error", "操作失败")
                except Exception:
                    msg = "操作失败"
                raise ValueError(msg)
            if request.get("download"):
                total = int(response.getheader("Content-Length") or 0)
                if transfer_id:
                    server.update_transfer(
                        transfer_id, name=os.path.basename(request["download"]),
                        direction="download", transferred=0, total=total, status="running",
                    )
                with open(request["download"], "wb") as dest:
                    received = 0
                    while True:
                        if transfer_id and server.is_transfer_cancelled(transfer_id):
                            raise ValueError("已取消下载")
                        chunk = response.read(262144)
                        if not chunk:
                            break
                        dest.write(chunk)
                        received += len(chunk)
                        if transfer_id:
                            server.update_transfer(transfer_id, transferred=received)
                if total and received != total:
                    raise ValueError("下载不完整")
                result = b""
            else:
                result = response.read()
            if transfer_id:
                server.finish_transfer(transfer_id, "done")
            return {"data": base64.b64encode(result).decode("ascii")}
        except Exception:
            if transfer_id:
                status = "cancelled" if server.is_transfer_cancelled(transfer_id) else "error"
                server.finish_transfer(transfer_id, status)
            raise
        finally:
            if source:
                source.close()
            connection.close()

    def handle_client(handle):
        try:
            size = struct.unpack("<I", read_exact(handle, 4))[0]
            if size > 1048576:
                raise ValueError("请求过大")
            request = json.loads(read_exact(handle, size))
            try:
                result = forward(request)
            except Exception as error:
                result = {"error": str(error)}
            encoded = json.dumps(result, ensure_ascii=False).encode("utf8")
            write_all(handle, struct.pack("<I", len(encoded)) + encoded)
            kernel.FlushFileBuffers(handle)
        except (OSError, ValueError):
            pass
        finally:
            kernel.DisconnectNamedPipe(handle)
            kernel.CloseHandle(handle)
            slots.release()

    # Keep descriptor pinned on server object for process lifetime so worker threads can safely use it.
    server._pipe_descriptor = descriptor
    # Create the first instance with FILE_FLAG_FIRST_PIPE_INSTANCE to prevent name squatting,
    # then spawn a pool of concurrent listener threads so simultaneous bursts never hit ERROR_PIPE_BUSY.
    LISTENER_POOL = 8
    initial_handles = [create_pipe(first_instance=True)]
    for _ in range(LISTENER_POOL - 1):
        initial_handles.append(create_pipe(first_instance=False))

    def serve_worker(initial_handle):
        handle = initial_handle
        while True:
            connected = kernel.ConnectNamedPipe(handle, None)
            err = ctypes.get_last_error()
            if not connected and err != 535:
                kernel.CloseHandle(handle)
                time.sleep(0.05)
                handle = create_pipe(first_instance=False)
                continue
            slots.acquire()
            next_handle = create_pipe(first_instance=False)
            threading.Thread(target=handle_client, args=(handle,), daemon=True).start()
            handle = next_handle

    for h in initial_handles:
        threading.Thread(target=serve_worker, args=(h,), daemon=True).start()
    config = {"pipe": name, "token": token}
    tmp = data_dir / "native-pipe.tmp"
    tmp.write_text(json.dumps(config), encoding="utf8")
    tmp.replace(data_dir / "native-pipe.json")
