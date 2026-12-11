"""Build a single-file Windows x64 executable embedding Python + backend + native WinForms UI."""

import argparse
import importlib.util
import os
import subprocess
import sys
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
PYTHON = Path(sys.base_prefix)
SKIP = {
    "__pycache__", "site-packages", "distutils", "idlelib", "ensurepip",
    "test", "tests", "tkinter", "turtledemo", "venv", "lib2to3", "unittest",
}


def build(backend_dir, output_exe, embed_runtime=None):
    if os.name != "nt" or sys.maxsize < 2**32:
        raise SystemExit("Please build on Windows x64.")
    if not (backend_dir / "main.py").is_file():
        raise SystemExit(f"Missing backend entry point: {backend_dir / 'main.py'}")

    payload = HERE / "payload.zip"
    try:
        with zipfile.ZipFile(payload, "w", zipfile.ZIP_DEFLATED) as out:
            if embed_runtime and Path(embed_runtime).is_dir():
                for source in Path(embed_runtime).iterdir():
                    if source.suffix in (".dll", ".pyd", ".zip") or source.name == "LICENSE.txt":
                        out.write(source, source.name)
            else:
                ver_tag = f"{sys.version_info.major}{sys.version_info.minor}"
                stdlib_zip = HERE / f"python{ver_tag}.zip"
                with zipfile.ZipFile(stdlib_zip, "w", zipfile.ZIP_DEFLATED) as z:
                    for source in sorted((PYTHON / "Lib").rglob("*.py")):
                        rel = source.relative_to(PYTHON / "Lib")
                        if not SKIP.intersection(rel.parts):
                            z.write(source, rel)
                out.write(stdlib_zip, stdlib_zip.name, zipfile.ZIP_STORED)
                stdlib_zip.unlink(missing_ok=True)
                for pattern in ("python*.dll", "vcruntime*.dll", "LICENSE.txt"):
                    for f in PYTHON.glob(pattern):
                        if f.is_file():
                            out.write(f, f.name)
                dll_dir = PYTHON / "DLLs"
                if dll_dir.is_dir():
                    for f in dll_dir.iterdir():
                        if f.suffix in (".pyd", ".dll") and not f.name.startswith(("_tkinter", "tcl", "tk")):
                            out.write(f, f.name)

            for package in ("cryptography", "cffi", "pycparser", "qrcode"):
                spec = importlib.util.find_spec(package)
                if spec is None or not spec.origin:
                    raise SystemExit(f"Missing required Python package: {package} (pip install {package})")
                directory = Path(spec.origin).parent
                for source in directory.rglob("*"):
                    if source.is_file() and "__pycache__" not in source.parts:
                        out.write(source, Path(package) / source.relative_to(directory))
            cffi_spec = importlib.util.find_spec("_cffi_backend")
            if cffi_spec and cffi_spec.origin:
                backend = Path(cffi_spec.origin)
                out.write(backend, backend.name)

            for source in sorted(backend_dir.rglob("*")):
                rel = source.relative_to(backend_dir)
                if source.is_file() and "__pycache__" not in rel.parts and source.suffix != ".pyc":
                    out.write(source, Path("app") / rel)

        compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
        output_exe.parent.mkdir(parents=True, exist_ok=True)
        args = [
            compiler, "/nologo", "/codepage:65001", "/platform:x64", "/target:winexe",
            "/optimize+",
            "/reference:System.IO.Compression.dll",
            "/reference:System.IO.Compression.FileSystem.dll",
            "/reference:System.Windows.Forms.dll",
            "/reference:System.Drawing.dll",
            "/reference:System.Web.Extensions.dll",
            f"/resource:{payload},app.zip",
            f"/out:{output_exe}",
        ]
        icon = HERE / "near.ico"
        if icon.exists():
            args.append(f"/win32icon:{icon}")
        args += [HERE / "Launcher.cs", HERE / "DesktopClient.cs"]
        subprocess.run([str(a) for a in args], check=True)
        print(f"Built {output_exe} ({output_exe.stat().st_size / 1048576:.1f} MiB)")
    finally:
        payload.unlink(missing_ok=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--backend", type=Path, default=ROOT / "backend")
    parser.add_argument("--output", type=Path, default=ROOT / "dist" / "近传桌面版.exe")
    parser.add_argument("--embed-runtime", type=Path, default=None)
    opts = parser.parse_args()
    build(opts.backend.resolve(), opts.output.resolve(), opts.embed_runtime)
