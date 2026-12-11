"""Cross-language Python <-> Java E2EE v1 interoperability & enforcement check."""

import json
import os
import shutil
import ssl
import subprocess
import sys
import tempfile
import threading
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "backend"))

from server import create_server
from tls import create_context


def find_jdk_bin(tool):
    java_home = os.environ.get("JAVA_HOME", "").strip()
    ext = ".exe" if os.name == "nt" else ""
    if java_home:
        candidate = Path(java_home) / "bin" / f"{tool}{ext}"
        if candidate.is_file():
            return str(candidate)
    found = shutil.which(tool)
    if found:
        return found
    raise SystemExit(f"Could not find {tool}. Please install JDK 11+ or set JAVA_HOME.")


def main():
    javac = find_jdk_bin("javac")
    java = find_jdk_bin("java")

    with tempfile.TemporaryDirectory() as tmp:
        d = Path(tmp).resolve()
        classes_dir = d / "classes"
        classes_dir.mkdir()
        subprocess.run(
            [
                javac, "-encoding", "UTF-8", "-d", str(classes_dir),
                str(ROOT / "android/src/com/jinchuan/app/E2eeCrypto.java"),
                str(ROOT / "tests/E2eeJavaProbe.java"),
            ],
            check=True,
        )

        ctx, _fp = create_context(d, "127.0.0.1")
        srv = create_server(d / "Transfers", d / "web", host="127.0.0.1")
        srv.tls_context = ctx
        srv.scheme = "https"
        srv.tunnel_host = "simulated-tunnel.trycloudflare.com"
        srv.tunnel_url = "https://" + srv.tunnel_host
        threading.Thread(target=srv.serve_forever, daemon=True).start()
        base = f"https://127.0.0.1:{srv.server_port}"
        client = ssl.create_default_context(cafile=str(d / "tls-cert.pem"))
        try:
            req = urllib.request.Request(
                base + "/api/pair",
                json.dumps({"host": srv.host_token}).encode(),
                headers={"Content-Type": "application/json"},
            )
            with urllib.request.urlopen(req, context=client) as r:
                host_cookie = r.headers["Set-Cookie"].split(";")[0]

            res = subprocess.run(
                [java, "-cp", str(classes_dir), "E2eeJavaProbe",
                 base, srv.pair_token, host_cookie, srv.tunnel_host],
                check=True,
                capture_output=True,
                text=True,
                encoding="utf-8",
            )
            print(res.stdout.strip())
            if res.stderr:
                print(res.stderr.strip(), file=sys.stderr)
        finally:
            srv.shutdown()
            srv.server_close()

    print("ALL E2EE PYTHON <-> JAVA INTEROP CHECKS PASSED!")


if __name__ == "__main__":
    main()
