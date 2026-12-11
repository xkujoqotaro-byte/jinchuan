"""End-to-end encryption (E2EE) primitives for 近传.

Protocol JinChuan E2EE v1:
- Key Agreement: Ephemeral ECDH on NIST P-256 (X.509 SPKI DER public keys)
- Key Derivation: HKDF-SHA256(ikm=ecdh_shared, salt=SHA256(pair_token), info=b"jinchuan-e2ee-v1") -> 32-byte key
- MITM Protection: 6-digit SAS code derived from SHA256(b"jinchuan-sas-v1|" + host_pub_der + phone_pub_der + request_id)
- JSON Payloads: AES-256-GCM with 12-byte random nonce and context AAD ("state" / "msg")
- File Streams: JCE1 binary framing with encrypted metadata (filename + real size) and
  256 KiB AES-256-GCM chunks authenticated with 8-byte big-endian sequence numbers.
"""

import base64
import hashlib
import hmac
import json
import os
import secrets
import struct

from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
from cryptography.hazmat.primitives.kdf.hkdf import HKDF

E2EE_MAGIC = b"JCE1"
E2EE_CHUNK_PLAIN = 256 * 1024
GCM_NONCE_LEN = 12
GCM_TAG_LEN = 16


def generate_ecdh_keypair():
    priv = ec.generate_private_key(ec.SECP256R1())
    pub_der = priv.public_key().public_bytes(
        serialization.Encoding.DER,
        serialization.PublicFormat.SubjectPublicKeyInfo,
    )
    return priv, pub_der


def derive_session_key(priv_key, peer_pub_b64, pair_token):
    peer_der = base64.b64decode(peer_pub_b64, validate=True)
    if len(peer_der) < 32 or len(peer_der) > 512:
        raise ValueError("无效的端到端加密公钥")
    peer_pub = serialization.load_der_public_key(peer_der)
    if not isinstance(peer_pub, ec.EllipticCurvePublicKey) or not isinstance(peer_pub.curve, ec.SECP256R1):
        raise ValueError("不支持的加密曲线")
    shared = priv_key.exchange(ec.ECDH(), peer_pub)
    salt = hashlib.sha256(pair_token.encode("utf-8")).digest()
    key = HKDF(
        algorithm=hashes.SHA256(),
        length=32,
        salt=salt,
        info=b"jinchuan-e2ee-v1",
    ).derive(shared)
    return key, peer_der


def compute_sas_code(host_pub_der, peer_pub_der, request_id):
    digest = hashlib.sha256(
        b"jinchuan-sas-v1|" + host_pub_der + peer_pub_der + request_id.encode("ascii")
    ).digest()
    val = int.from_bytes(digest[:4], "big") % 1_000_000
    return f"{val:06d}"


def compute_reconnect_proof(e2ee_key, device_id, ts_str, nonce):
    msg = f"jinchuan-reconnect-v1|{device_id}|{ts_str}|{nonce}".encode("utf-8")
    return hmac.new(e2ee_key, msg, hashlib.sha256).hexdigest()


def encrypt_json(key, obj, aad):
    plain = json.dumps(obj, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    nonce = secrets.token_bytes(GCM_NONCE_LEN)
    ct = AESGCM(key).encrypt(nonce, plain, aad)
    return {
        "e2ee": 1,
        "nonce": base64.b64encode(nonce).decode("ascii"),
        "data": base64.b64encode(ct).decode("ascii"),
    }


def decrypt_json(key, envelope, aad):
    if not isinstance(envelope, dict) or envelope.get("e2ee") != 1:
        raise ValueError("消息未启用端到端加密")
    try:
        nonce = base64.b64decode(envelope["nonce"], validate=True)
        ct = base64.b64decode(envelope["data"], validate=True)
    except Exception:
        raise ValueError("端到端加密数据格式错误") from None
    if len(nonce) != GCM_NONCE_LEN or len(ct) < GCM_TAG_LEN:
        raise ValueError("端到端加密数据长度无效")
    try:
        plain = AESGCM(key).decrypt(nonce, ct, aad)
        return json.loads(plain.decode("utf-8"))
    except Exception:
        raise ValueError("端到端解密验证失败，密钥不匹配或数据被篡改") from None


def _read_exact(stream, count, remaining_box):
    if count < 0 or count > remaining_box[0]:
        raise ValueError("加密文件流长度异常")
    buf = bytearray()
    while len(buf) < count:
        chunk = stream.read(count - len(buf))
        if not chunk:
            raise ValueError("加密传输中断，请重新发送")
        buf.extend(chunk)
    remaining_box[0] -= count
    return bytes(buf)


def read_encrypted_file_meta(key, in_stream, remaining_box):
    magic = _read_exact(in_stream, 4, remaining_box)
    if magic != E2EE_MAGIC:
        raise ValueError("加密文件头无效")
    meta_ct_len = struct.unpack(">I", _read_exact(in_stream, 4, remaining_box))[0]
    if meta_ct_len < GCM_TAG_LEN or meta_ct_len > 8192:
        raise ValueError("加密文件元数据长度异常")
    nonce = _read_exact(in_stream, GCM_NONCE_LEN, remaining_box)
    meta_ct = _read_exact(in_stream, meta_ct_len, remaining_box)
    try:
        plain = AESGCM(key).decrypt(nonce, meta_ct, b"file-meta")
        meta = json.loads(plain.decode("utf-8"))
    except Exception:
        raise ValueError("文件元数据解密失败，密钥不匹配或内容被篡改") from None
    if not isinstance(meta, dict):
        raise ValueError("文件元数据格式错误")
    return meta


def stream_decrypt_file_body(key, in_stream, remaining_box, expected_plain_size, out_file):
    aes = AESGCM(key)
    seq = 0
    written = 0
    while True:
        ct_len = struct.unpack(">I", _read_exact(in_stream, 4, remaining_box))[0]
        if ct_len == 0:
            break
        if ct_len < GCM_TAG_LEN or ct_len > E2EE_CHUNK_PLAIN + GCM_TAG_LEN:
            raise ValueError("加密数据块长度异常")
        nonce = _read_exact(in_stream, GCM_NONCE_LEN, remaining_box)
        ct = _read_exact(in_stream, ct_len, remaining_box)
        aad = b"file-chunk-" + struct.pack(">Q", seq)
        try:
            plain = aes.decrypt(nonce, ct, aad)
        except Exception:
            raise ValueError("文件内容解密校验失败，数据可能被篡改") from None
        if written + len(plain) > expected_plain_size:
            raise ValueError("解密后的文件超出声明大小")
        out_file.write(plain)
        written += len(plain)
        seq += 1
    if written != expected_plain_size or remaining_box[0] != 0:
        raise ValueError("加密文件传输不完整，请重试")
    return written


def calc_encrypted_stream_length(meta_bytes_len, plain_size):
    meta_ct_len = meta_bytes_len + GCM_TAG_LEN
    total = 4 + 4 + GCM_NONCE_LEN + meta_ct_len
    if plain_size > 0:
        full_chunks, rem = divmod(plain_size, E2EE_CHUNK_PLAIN)
        total += full_chunks * (4 + GCM_NONCE_LEN + E2EE_CHUNK_PLAIN + GCM_TAG_LEN)
        if rem:
            total += 4 + GCM_NONCE_LEN + rem + GCM_TAG_LEN
    total += 4  # EOF 0-length marker
    return total


def build_encrypted_file_header(key, meta_obj):
    plain = json.dumps(meta_obj, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    nonce = secrets.token_bytes(GCM_NONCE_LEN)
    ct = AESGCM(key).encrypt(nonce, plain, b"file-meta")
    header = E2EE_MAGIC + struct.pack(">I", len(ct)) + nonce + ct
    return header, len(plain)


def stream_encrypt_file_body(key, in_file, plain_size, out_writer):
    aes = AESGCM(key)
    seq = 0
    remaining = plain_size
    while remaining > 0:
        chunk = in_file.read(min(remaining, E2EE_CHUNK_PLAIN))
        if not chunk:
            raise IOError("源文件读取中断")
        nonce = secrets.token_bytes(GCM_NONCE_LEN)
        aad = b"file-chunk-" + struct.pack(">Q", seq)
        ct = aes.encrypt(nonce, chunk, aad)
        out_writer.write(struct.pack(">I", len(ct)))
        out_writer.write(nonce)
        out_writer.write(ct)
        remaining -= len(chunk)
        seq += 1
    out_writer.write(struct.pack(">I", 0))
