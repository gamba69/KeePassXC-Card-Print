"""Independent synthetic model of KPC-META/1 CBOR size and compression.

Requires Python Brotli. Does not exercise the .NET code, KDBX, or secrets.
Run: python tests/vectors/kpc_meta_state_sizes.py
"""
import base64
import gzip
import random
import struct
import time
import brotli


def head(major, n):
    if n < 24:
        return bytes([major * 32 + n])
    for marker, size in [(24, 1), (25, 2), (26, 4), (27, 8)]:
        if n < 1 << (8 * size):
            return bytes([major * 32 + marker]) + n.to_bytes(size, 'big')
    raise ValueError(n)


def cbor(x):
    if x is None:
        return b'\xf6'
    if isinstance(x, bool):
        return b'\xf5' if x else b'\xf4'
    if isinstance(x, int):
        return head(0, x) if x >= 0 else head(1, -1-x)
    if isinstance(x, bytes):
        return head(2, len(x)) + x
    if isinstance(x, str):
        b = x.encode('utf-8')
        return head(3, len(b)) + b
    if isinstance(x, list):
        return head(4, len(x)) + b''.join(map(cbor, x))
    raise TypeError(type(x))


def fixture(n, archive, ordinary):
    rng = random.Random(127 + n)
    def uid():
        return rng.getrandbits(128).to_bytes(16, 'big')
    ids = sorted(uid() for _ in range(n))
    records, revisions, cards = [], [], []
    for i, entry in enumerate(ids):
        record = [entry]
        if archive:
            record.append(uid())
        if ordinary:
            # Confirmed, one complete part, known date and count, no HMAC.
            record.append([7, 1, None, 1797321600, 1, None])
        records.append(record)
        if archive:
            revision = uid()
            revisions.append([revision, i, 0, [], 140, 100, 0, None, 1797321600, None])
            cards.append([uid(), [revision, 0, 1]])
    revisions.sort(key=lambda r: r[0])
    ref = {r[0]: i for i, r in enumerate(revisions)}
    cards.sort(key=lambda c: c[0])
    for card in cards:
        card[1][0] = ref[card[1][0]]
    profiles = [[3, 374, int.from_bytes(struct.pack('>d', 50.0), 'big'), None]] if archive else []
    return [1, uid(), uid(), uid(), False, [], profiles, records, revisions, cards]


def main():
    # Independent empty-state vector, matching the C# regression test.
    empty = [1, bytes.fromhex('00000001'+'00'*12), bytes.fromhex('00000002'+'00'*12), bytes.fromhex('00000003'+'00'*12), False, [], [], [], [], []]
    assert cbor(empty).hex() == '8a01' + ''.join('50'+f'{i:08x}'+'00'*12 for i in (1,2,3)) + 'f48080808080'
    print('n,mode,raw,q6,q9,q11,base64_q6,gzip_base64_q6,ms6,ms9,ms11')
    for n in (100, 1000, 10000):
        for mode, archive, ordinary in [('ordinary', False, True), ('archive', True, False), ('mixed', True, True)]:
            raw = cbor(fixture(n, archive, ordinary))
            compressed, times = [], []
            for q in (6, 9, 11):
                start = time.perf_counter()
                b = brotli.compress(raw, quality=q, lgwin=22)
                times.append(round((time.perf_counter()-start)*1000, 1))
                assert brotli.decompress(b) == raw
                compressed.append(b)
            encoded = base64.b64encode(struct.pack('>I', len(raw)) + compressed[0])
            print(n, mode, len(raw), *(len(b) for b in compressed), len(encoded), len(gzip.compress(encoded, mtime=0)), *times, sep=',')


if __name__ == '__main__':
    main()
