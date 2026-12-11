"""Windows launcher for the local file-transfer service."""

import ctypes
import hashlib
import ipaddress
import os
from pathlib import Path
import socket
import struct
import sys
import subprocess
import webbrowser

from server import create_server
from tls import create_context


def routed_address():
    """Look up the IPv4 default route locally; this sends no packets."""
    if os.name != "nt":
        return None
    from ctypes import wintypes

    iphlp = ctypes.windll.iphlpapi
    destination = struct.unpack("=I", socket.inet_aton("1.1.1.1"))[0]
    interface = wintypes.DWORD()
    if iphlp.GetBestInterface(ctypes.c_uint32(destination), ctypes.byref(interface)):
        return None
    size = wintypes.ULONG()
    iphlp.GetIpAddrTable(None, ctypes.byref(size), False)
    if not size.value:
        return None
    table = ctypes.create_string_buffer(size.value)
    if iphlp.GetIpAddrTable(table, ctypes.byref(size), False):
        return None
    count = struct.unpack_from("=I", table)[0]
    for index in range(count):
        # MIB_IPADDRROW contains five DWORDs followed by two USHORTs.
        address, adapter = struct.unpack_from("=4sI", table, 4 + 24 * index)
        if adapter == interface.value:
            return socket.inet_ntoa(address)
    return None


PRIVATE_NETS = (
    ipaddress.ip_network("10.0.0.0/8"),
    ipaddress.ip_network("172.16.0.0/12"),
    ipaddress.ip_network("192.168.0.0/16"),
)
MESH_NET = ipaddress.ip_network("100.64.0.0/10")


def _is_rfc1918(address):
    try:
        ip = ipaddress.ip_address(address)
        return any(ip in block for block in PRIVATE_NETS)
    except ValueError:
        return False


def _is_mesh_vpn(address):
    try:
        return ipaddress.ip_address(address) in MESH_NET
    except ValueError:
        return False


def mesh_interfaces():
    """Return [(ip, network), ...] for detected Tailscale / CGNAT mesh adapters (100.64.0.0/10)."""
    found = []
    seen = set()
    if os.name == "nt":
        try:
            from ctypes import wintypes
            api = ctypes.windll.iphlpapi
            size = wintypes.ULONG()
            api.GetIpAddrTable(None, ctypes.byref(size), False)
            if size.value:
                table = ctypes.create_string_buffer(size.value)
                if not api.GetIpAddrTable(table, ctypes.byref(size), False):
                    for index in range(struct.unpack_from("=I", table)[0]):
                        ip_bytes, _adapter, mask_bytes = struct.unpack_from("=4sI4s", table, 4 + 24 * index)
                        ip_str = socket.inet_ntoa(ip_bytes)
                        if ip_str not in seen and _is_mesh_vpn(ip_str):
                            seen.add(ip_str)
                            # Allow the entire 100.64.0.0/10 mesh range on this adapter (Tailscale uses /32 host masks)
                            found.append((ip_str, MESH_NET))
        except Exception:
            pass
    return found


def _all_interface_ipv4():
    result = []
    if os.name == "nt":
        try:
            from ctypes import wintypes
            api = ctypes.windll.iphlpapi
            size = wintypes.ULONG()
            api.GetIpAddrTable(None, ctypes.byref(size), False)
            if size.value:
                table = ctypes.create_string_buffer(size.value)
                if not api.GetIpAddrTable(table, ctypes.byref(size), False):
                    for index in range(struct.unpack_from("=I", table)[0]):
                        ip_bytes = struct.unpack_from("=4s", table, 4 + 24 * index)[0]
                        result.append(socket.inet_ntoa(ip_bytes))
        except Exception:
            pass
    try:
        result.extend(item[4][0] for item in socket.getaddrinfo(
            socket.gethostname(), None, socket.AF_INET, socket.SOCK_STREAM
        ))
    except OSError:
        pass
    return result


def lan_address():
    # Prefer an RFC1918 default-route address, skipping VPN/Clash TUN (e.g. 198.18.0.1)
    # and preferring real LAN client IPs over virtual bridge *.1 gateways (WSL/Hyper-V/VMware).
    routed = routed_address()
    seen = []
    for candidate in ([routed] if routed else []) + _all_interface_ipv4():
        if candidate and candidate not in seen and _is_rfc1918(candidate):
            seen.append(candidate)
    if not seen:
        return "127.0.0.1"
    if routed in seen and not routed.endswith(".1"):
        return routed

    def rank(addr):
        is_gateway = 1 if addr.endswith(".1") else 0
        # 192.168.* (home/office Wi-Fi) > 10.* > 172.16-31.* (often WSL/Docker)
        prefix = 0 if addr.startswith("192.168.") else (1 if addr.startswith("10.") else 2)
        return (is_gateway, prefix)

    seen.sort(key=rank)
    return seen[0]


def lan_subnet(address):
    """Read this interface's subnet mask locally, failing closed if unavailable."""
    from ctypes import wintypes
    size = wintypes.ULONG()
    api = ctypes.windll.iphlpapi
    api.GetIpAddrTable(None, ctypes.byref(size), False)
    table = ctypes.create_string_buffer(size.value)
    if api.GetIpAddrTable(table, ctypes.byref(size), False):
        raise RuntimeError("无法确认局域网范围，请检查网络连接")
    for index in range(struct.unpack_from("=I", table)[0]):
        ip, adapter, mask = struct.unpack_from("=4sI4s", table, 4 + 24 * index)
        if socket.inet_ntoa(ip) == address:
            return ipaddress.ip_network(address + "/" + socket.inet_ntoa(mask), strict=False)
    raise RuntimeError("无法确认局域网范围，请重新连接 Wi-Fi")


def instance_lock(data_dir):
    digest = hashlib.sha256(str(data_dir).casefold().encode()).hexdigest()[:24]
    api = ctypes.WinDLL("kernel32", use_last_error=True)
    api.CreateMutexW.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_wchar_p]
    api.CreateMutexW.restype = ctypes.c_void_p
    handle = api.CreateMutexW(None, False, "Local\\JinChuan-" + digest)
    if not handle:
        raise ctypes.WinError(ctypes.get_last_error())
    return handle, ctypes.get_last_error() == 183


def resolve_data_dir():
    explicit = os.environ.get("JINCHUAN_DATA_DIR", "").strip()
    if explicit:
        return Path(explicit).resolve()
    local = os.environ.get("LOCALAPPDATA", "").strip()
    if local and not local.casefold().startswith("c:\\users\\"):
        return Path(local) / "JinChuan"
    if Path("D:\\").exists():
        return Path("D:\\JinChuan\\Data")
    return Path(local or str(Path.home())) / "JinChuan"


def _clean_staging(data_dir):
    staging = data_dir / "Staging"
    if staging.is_dir():
        import shutil
        shutil.rmtree(staging, ignore_errors=True)


def serve():
    app_dir = Path(__file__).resolve().parent
    data_dir = resolve_data_dir()
    data_dir.mkdir(parents=True, exist_ok=True)
    _clean_staging(data_dir)
    # Limit the application's cached keys and conversation to this Windows user.
    who = subprocess.run(["whoami", "/user", "/fo", "csv", "/nh"], capture_output=True,
                         creationflags=subprocess.CREATE_NO_WINDOW, check=True)
    import re
    sid = re.search(rb"S-1-5-[0-9-]+", who.stdout).group().decode("ascii")
    subprocess.run(["icacls", str(data_dir), "/inheritance:r", "/grant:r",
                    f"*{sid}:(OI)(CI)F", "*S-1-5-18:(OI)(CI)F"],
                   capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW, check=True)
    control_file = data_dir / "desktop-session.txt"
    mutex, active = instance_lock(data_dir)
    try:
        if active:
            try:
                address = control_file.read_text(encoding="ascii").strip()
            except OSError:
                address = ""
            if address.startswith("https://127.0.0.1:") and "--no-browser" not in sys.argv:
                webbrowser.open(address)
            else:
                print("近传正在启动，请稍候。")
            return
        control_file.unlink(missing_ok=True)
        lan_ip = lan_address()
        subnet = lan_subnet(lan_ip)
        mesh_ifaces = mesh_interfaces()
        if lan_ip != "127.0.0.1" and not _is_rfc1918(lan_ip):
            raise RuntimeError("请连接使用私有局域网地址的 Wi-Fi 后再启动")
        tls_context, fingerprint = create_context(data_dir, lan_ip, [ip for ip, _ in mesh_ifaces])
        options = dict(storage_dir=data_dir / "Transfers", web_dir=app_dir / "web", lan_ip=lan_ip)
        try:
            server = create_server(port=7863, **options)
        except OSError as error:
            if error.winerror not in (10048, 10013):
                raise
            server = create_server(port=0, **options)
        with server:
            server.native_mode = "--native" in sys.argv
            server.data_dir = data_dir
            server.allowed_network = subnet
            server.extra_interfaces = mesh_ifaces
            server.tls_context = tls_context
            server.scheme = "https"
            server.lan_url = server.lan_url.replace("http://", "https://")
            server.mesh_url = f"https://{mesh_ifaces[0][0]}:{server.server_port}/" if mesh_ifaces else ""
            server.fingerprint = fingerprint
            if server.native_mode:
                from native_pipe import start_bridge
                start_bridge(server, data_dir, sid)
            from tunnel import Tunnel
            exe_dir = Path(os.environ.get("JINCHUAN_APP_DIR") or Path(sys.argv[0]).resolve().parent)
            server.tunnel = Tunnel(server, exe_dir, data_dir)
            from discovery import LanDiscovery
            server.discovery = LanDiscovery(server)
            server.discovery.start()
            desktop = f"https://127.0.0.1:{server.server_port}/#host={server.host_token}"
            temporary = control_file.with_suffix(".tmp")
            temporary.write_text(desktop, encoding="ascii")
            temporary.replace(control_file)
            print("\n  近传   ·   手机电脑文件互传\n", flush=True)
            print("  电脑工作台已启动。请在电脑网页上查看二维码。")
            if lan_ip == "127.0.0.1":
                print("  尚未找到局域网地址。请连接 Wi-Fi 或网线，然后重新启动近传。")
            else:
                print(f"  手机手动连接    https://{lan_ip}:{server.server_port}/")
                print(f"  本次配对码      {server.pair_code}")
            print("\n  请保留此窗口。关闭窗口或按 Ctrl+C 可停止传输。")
            print("  再次双击近传，可重新打开电脑工作台。", flush=True)
            print("  首次连接请核对本机证书 SHA-256 指纹后，再确认浏览器证书提示。")
            print("  " + fingerprint, flush=True)
            if "--no-browser" in sys.argv or not webbrowser.open(desktop):
                print("  请在本机浏览器中打开    " + desktop, flush=True)
            try:
                server.serve_forever()
            except KeyboardInterrupt:
                pass
            finally:
                if server.tunnel is not None:
                    server.tunnel.stop()
                if server.discovery is not None:
                    server.discovery.stop()
                _clean_staging(data_dir)
    finally:
        if not active:
            control_file.unlink(missing_ok=True)
            (data_dir / "native-pipe.json").unlink(missing_ok=True)
        ctypes.windll.kernel32.CloseHandle(ctypes.c_void_p(mutex))


if __name__ == "__main__":
    try:
        ctypes.windll.kernel32.SetConsoleTitleW("近传 · 局域网文件互传")
        serve()
    except Exception as error:
        print(f"近传启动失败：{error}", file=sys.stderr, flush=True)
        if sys.stdin and sys.stdin.isatty():
            try:
                input("按回车键退出。")
            except EOFError:
                pass
        sys.exit(1)
