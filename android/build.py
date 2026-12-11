"""Build a lightweight signed Android APK without Gradle.

Environment variables (optional if auto-detected):
  JAVA_HOME        Path to JDK 17+
  ANDROID_SDK_ROOT Path to Android SDK (needs platforms/android-35 and build-tools)
  ZXING_JAR        Path to zxing core-*.jar
"""

import json
import os
import secrets
import shutil
import subprocess
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent


def find_path(env_name, fallback_hint):
    val = os.environ.get(env_name, "").strip()
    if val and Path(val).exists():
        return Path(val)
    raise SystemExit(f"Please set {env_name} ({fallback_hint}).")


def main():
    jdk = find_path("JAVA_HOME", "path to JDK 17+")
    sdk = find_path("ANDROID_SDK_ROOT", "path to Android SDK")
    zxing = find_path("ZXING_JAR", "path to zxing-core jar")

    android_jar = sdk / "platforms" / "android-35" / "android.jar"
    if not android_jar.is_file():
        raise SystemExit(f"Missing {android_jar}")
    build_tools_root = sdk / "build-tools"
    build_tools = sorted(build_tools_root.iterdir())[-1]

    env = {**os.environ, "JAVA_HOME": str(jdk)}
    env["PATH"] = str(jdk / "bin") + os.pathsep + env["PATH"]

    def run(args):
        subprocess.run([str(a) for a in args], env=env, check=True)

    sources = sorted((HERE / "src").rglob("*.java"))
    classes_dir = HERE / "classes"
    dex_dir = HERE / "dex"
    for d in (classes_dir, dex_dir):
        if d.exists():
            shutil.rmtree(d)
        d.mkdir(parents=True)

    ext = ".exe" if os.name == "nt" else ""
    sep = ";" if os.name == "nt" else ":"
    run([jdk / f"bin/javac{ext}", "-encoding", "UTF-8", "-source", "8", "-target", "8",
         "-classpath", f"{android_jar}{sep}{zxing}", "-d", classes_dir, *sources])

    classes_jar = HERE / "classes.jar"
    with zipfile.ZipFile(classes_jar, "w") as z:
        for p in classes_dir.rglob("*.class"):
            z.write(p, p.relative_to(classes_dir))

    run([jdk / f"bin/java{ext}", "-cp", build_tools / "lib/d8.jar", "com.android.tools.r8.D8",
         "--lib", android_jar, "--min-api", "26", "--output", dex_dir, classes_jar, zxing])

    res_zip = HERE / "resources.zip"
    base_apk = HERE / "base.apk"
    aligned_apk = HERE / "aligned.apk"
    run([build_tools / f"aapt2{ext}", "compile", "--dir", HERE / "res", "-o", res_zip])
    run([build_tools / f"aapt2{ext}", "link", "-I", android_jar, "--manifest", HERE / "AndroidManifest.xml", "-o", base_apk, res_zip])
    with zipfile.ZipFile(base_apk, "a") as z:
        for p in dex_dir.glob("*.dex"):
            z.write(p, p.name)
    run([build_tools / f"zipalign{ext}", "-f", "4", base_apk, aligned_apk])

    secretfile = HERE / "signing.json"
    keystore = HERE / "release.jks"
    if not secretfile.exists() or not keystore.exists():
        password = secrets.token_urlsafe(32)
        secretfile.write_text(json.dumps({"password": password}), encoding="utf-8")
        run([jdk / f"bin/keytool{ext}", "-genkeypair", "-keystore", keystore,
             "-storepass", password, "-keypass", password, "-alias", "jinchuan",
             "-keyalg", "RSA", "-keysize", "3072", "-validity", "3650", "-dname", "CN=JinChuan SelfSigned"])
    password = json.loads(secretfile.read_text(encoding="utf-8"))["password"]
    env["JINCHUAN_SIGNING_PASSWORD"] = password

    out_apk = ROOT / "dist" / "近传安卓版.apk"
    out_apk.parent.mkdir(parents=True, exist_ok=True)
    run([jdk / f"bin/java{ext}", "-jar", build_tools / "lib/apksigner.jar", "sign",
         "--ks", keystore, "--ks-key-alias", "jinchuan",
         "--ks-pass", "env:JINCHUAN_SIGNING_PASSWORD", "--key-pass", "env:JINCHUAN_SIGNING_PASSWORD",
         "--out", out_apk, aligned_apk])
    run([jdk / f"bin/java{ext}", "-jar", build_tools / "lib/apksigner.jar", "verify", "--verbose", out_apk])
    print(f"Built {out_apk} ({out_apk.stat().st_size / 1024:.1f} KiB)")


if __name__ == "__main__":
    main()
