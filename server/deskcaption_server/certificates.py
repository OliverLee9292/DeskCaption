"""The server's self-signed certificate. The apps accept exactly this one, by its SHA-256 (it is in the invite code)."""

import datetime
import ipaddress
import os
import ssl
from pathlib import Path

from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from cryptography.x509.oid import ExtendedKeyUsageOID, NameOID

from .config import ConfigError
from .messages import tr

MISSING = "there is no certificate"
SETUP = "run: deskcaption-server setup"
ADVICE = "restore server/certs from your backup, or: deskcaption-server setup --new-certificate (then new invites)"


def create(host: str, certificate: Path, key: Path) -> None:
    private = ec.generate_private_key(ec.SECP256R1())
    name = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, "deskcaption"), x509.NameAttribute(NameOID.ORGANIZATION_NAME, "DeskCaption")])
    now = datetime.datetime.now(datetime.UTC)
    names = x509.SubjectAlternativeName([_name(host), _name("127.0.0.1"), _name("localhost")])
    signed = (
        x509.CertificateBuilder()
        .subject_name(name)
        .issuer_name(name)
        .public_key(private.public_key())
        .serial_number(x509.random_serial_number())
        .not_valid_before(now - datetime.timedelta(days=1))
        .not_valid_after(now + datetime.timedelta(days=3650))
        .add_extension(names, critical=False)
        .add_extension(x509.BasicConstraints(ca=False, path_length=None), critical=True)
        .add_extension(x509.ExtendedKeyUsage([ExtendedKeyUsageOID.SERVER_AUTH]), critical=False)
        .sign(private, hashes.SHA256())
    )
    certificate.parent.mkdir(parents=True, exist_ok=True)
    key.unlink(missing_ok=True)
    with os.fdopen(os.open(key, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600), "wb") as f:
        f.write(private.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption()))
    certificate.write_bytes(signed.public_bytes(serialization.Encoding.PEM))
    (certificate.parent / "fingerprint.txt").write_text(fingerprint(certificate), encoding="ascii")


def fingerprint(certificate: Path) -> str:
    return _read(certificate).fingerprint(hashes.SHA256()).hex().upper()


def names_host(certificate: Path, host: str) -> bool:
    names = _read(certificate).extensions.get_extension_for_class(x509.SubjectAlternativeName).value
    return _name(host) in list(names)


def days_left(certificate: Path) -> int:
    return (_read(certificate).not_valid_after_utc - datetime.datetime.now(datetime.UTC)).days


def problem(certificate: Path, key: Path) -> str:
    """Why the server could not start with these two files, "" if it can."""
    if not certificate.exists() or not key.exists():
        return MISSING
    try:
        x509.load_pem_x509_certificate(certificate.read_bytes())
    except ValueError:
        return tr("{} is damaged", certificate)
    except OSError as e:
        return tr("{} cannot be read: {}", certificate, e.strerror)
    try:
        ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER).load_cert_chain(certificate, key)
    except ssl.SSLError as e:
        return tr("{} does not belong to the certificate" if "MISMATCH" in str(e) else "{} is damaged", key)
    except OSError as e:
        return tr("{} cannot be read: {}", key, e.strerror)
    return ""


def advice(problem: str) -> str:
    return SETUP if problem == MISSING else ADVICE


def _read(certificate: Path) -> x509.Certificate:
    try:
        return x509.load_pem_x509_certificate(certificate.read_bytes())
    except FileNotFoundError:
        raise ConfigError(tr("{}; run: deskcaption-server setup", tr(MISSING))) from None
    except OSError as e:
        raise ConfigError(tr("{} cannot be read: {}", certificate, e.strerror)) from None
    except ValueError:
        raise ConfigError(tr("{} is damaged; {}", certificate, tr(ADVICE))) from None


def _name(host: str) -> x509.GeneralName:
    try:
        return x509.IPAddress(ipaddress.ip_address(host))
    except ValueError:
        return x509.DNSName(host)
