#!/usr/bin/env python3
"""Independent KPC-1 core vectors. Optional Python dependencies: brotli,
argon2-cffi, cryptography. No application code, no private input, no files.
The normal C# build uses frozen outputs and does not require Python.
"""
import hashlib
import struct
import uuid
import brotli
from argon2.low_level import hash_secret_raw, Type
from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
from cryptography.hazmat.primitives.kdf.hkdf import HKDF


def head(t, n):
    if n < 24:
        return bytes([t * 32 + n])
    for code, size in [(24, 1), (25, 2), (26, 4), (27, 8)]:
        if n < 1 << (size * 8):
            return bytes([t * 32 + code]) + n.to_bytes(size, 'big')
    raise ValueError('integer')


def cbor(v):
    if v is None:
        return b'\xf6'
    if isinstance(v, bool):
        return b'\xf5' if v else b'\xf4'
    if isinstance(v, int):
        return head(0, v) if v >= 0 else head(1, -1-v)
    if isinstance(v, bytes):
        return head(2, len(v)) + v
    if isinstance(v, str):
        b = v.encode('utf-8')
        return head(3, len(b)) + b
    if isinstance(v, list):
        return head(4, len(v)) + b''.join(cbor(x) for x in v)
    if isinstance(v, dict):
        pairs = sorted((cbor(k), cbor(x)) for k, x in v.items())
        return head(5, len(pairs)) + b''.join(k + x for k, x in pairs)
    raise TypeError(type(v))


def checked(b):
    return b + hashlib.sha256(b).digest()


def ident(n):
    return uuid.UUID(f'00112233-4455-4677-8899-aabbccddee{n:02x}').bytes


def vectors():
    db, entry, record, root, revision, card = (ident(n) for n in range(1, 7))
    empty_id = bytes(16)
    times = [0, 0, 0, 0, 0, False, 0]
    group = [root, None, 0, empty_id, times, [], 'Root', '', True,
             None, None, None, None, None, None]
    props = [root, 0, empty_id, [], '', '', '', None, None]
    raw = cbor({0: 1, 1: db, 2: entry, 3: record, 4: [group],
                5: [['Title', 'e\u0301\x00中', True], ['title', '', False]],
                6: times, 7: '', 8: [True, 0, '', []], 9: [], 10: [],
                11: [], 12: props, 13: [0, 0]})
    compressed = brotli.compress(raw, quality=6, lgwin=22)
    base = b'KPRE' + bytes([1, 0, 1, 0]) + revision + struct.pack('>II', len(raw), len(compressed))
    plain = checked(base + compressed)
    # Tiny KDF is strictly a public test vector; production creation uses 64 MiB.
    salt, nonce = bytes(range(16)), bytes(range(12))
    master = hash_secret_raw(b'SYNTHETIC_kpc_vector', salt, 3, 32, 4, 32, Type.ID, version=19)
    key = HKDF(algorithm=hashes.SHA256(), length=32, salt=bytes(32),
               info=b'KPC-1/record-key' + revision).derive(master)
    aad = base[:7] + b'\x01' + base[8:] + salt + struct.pack('>IIBB', 32, 3, 4, 19) + nonce
    encrypted = checked(aad + AESGCM(key).encrypt(nonce, compressed, aad))
    payload = record + revision + struct.pack('>IIHH', len(encrypted), 0, 0, 1) + encrypted
    packet = checked(b'KPCARCH\x00' + bytes([1, 0, 1, 0]) + card + bytes([1, 0]) + struct.pack('>H', len(payload)) + payload)
    assert AESGCM(key).decrypt(nonce, encrypted[70:-32], aad) == compressed
    assert brotli.decompress(compressed) == raw
    return {'Raw': raw, 'Plain': plain, 'Encrypted': encrypted, 'Packet': packet}


if __name__ == '__main__':
    for name, value in vectors().items():
        print(name, value.hex().upper())
