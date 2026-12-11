"""Generate a per-computer local certificate, never a bundled shared key."""
import datetime
import ipaddress
import ssl

from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import rsa
from cryptography.x509.oid import NameOID


def create_context(directory, address, extra_addresses=()):
    keyfile = directory / "tls-key.pem"
    certfile = directory / "tls-cert.pem"
    names = {address, "127.0.0.1"}
    for extra in extra_addresses or ():
        if extra:
            names.add(extra)
    if keyfile.exists():
        key = serialization.load_pem_private_key(keyfile.read_bytes(), password=None)
    else:
        key = rsa.generate_private_key(public_exponent=65537, key_size=3072)
        keyfile.write_bytes(key.private_bytes(serialization.Encoding.PEM,
                           serialization.PrivateFormat.PKCS8, serialization.NoEncryption()))
    renew = True
    if certfile.exists():
        cert = x509.load_pem_x509_certificate(certfile.read_bytes())
        saved = cert.extensions.get_extension_for_class(x509.SubjectAlternativeName).value
        renew = (not names.issubset({str(ip) for ip in saved.get_values_for_type(x509.IPAddress)})
                 or cert.not_valid_after_utc < datetime.datetime.now(datetime.timezone.utc) + datetime.timedelta(days=1))
    if renew:
        now = datetime.datetime.now(datetime.timezone.utc)
        subject = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, "JinChuan Local")])
        cert = (x509.CertificateBuilder().subject_name(subject).issuer_name(subject)
                .public_key(key.public_key()).serial_number(x509.random_serial_number())
                .not_valid_before(now - datetime.timedelta(minutes=5))
                .not_valid_after(now + datetime.timedelta(days=365))
                .add_extension(x509.SubjectAlternativeName([x509.IPAddress(ipaddress.ip_address(ip)) for ip in names]), False)
                .sign(key, hashes.SHA256()))
        certfile.write_bytes(cert.public_bytes(serialization.Encoding.PEM))
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    context.minimum_version = ssl.TLSVersion.TLSv1_2
    context.load_cert_chain(certfile, keyfile)
    fingerprint = ":".join(f"{byte:02X}" for byte in cert.fingerprint(hashes.SHA256()))
    return context, fingerprint
